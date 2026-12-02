#pragma warning disable xUnit1051 // hardware tests: a cancelled test run is handled by the timeouts below
using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Tests;

namespace StemSplitter.Cli.Tests.Integration;

/// <summary>
/// Real capture on the Mac Studio, driven the way a person does it: <c>Stem Splitter.app</c> started with <c>open</c> (the
/// system-audio and microphone permissions belong to the bundle, never to a test process or a terminal) and then the
/// command line talking to it through its control socket. The source is <c>afplay</c> playing a quiet 440 Hz tone; the
/// session's recorded stems are checked against the tone.
/// <para>
/// <b>These run sound through the speakers and silence it.</b> The master fader is set to -30 dB first, the tone is
/// -20 dBFS, captures last about 15 seconds, and the whole-system test mutes every app for those seconds (that is what
/// capturing the system means). Every test ends by stopping the capture, quitting its own copy of the app and checking that
/// no capture tap is left behind; a failed test still does that, and leaves a message if it could not.
/// </para>
/// Needs <c>native/build/make-app.sh</c> to have been run (the bundle is not rebuilt here). The app is started with a
/// temporary library and the test data root, never the owner's.
/// </summary>
[Hardware]
[Collection("m12-native")]
public class CaptureHardwareTests(IntegrationEnvironment env, ITestOutputHelper output)
{
    private const double ToneHz = 440;
    private const double ToneAmplitude = 0.1; // -20 dBFS
    private const double MasterDb = -30;

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly string[] Stems = ["drums", "bass", "other", "vocals"];

    // ------------------------------------------------------------------------------------------ the tests

    [Fact]
    public async Task Capturing_afplay_by_app_silences_it_plays_it_back_delayed_follows_a_restart_and_the_session_matches_the_tone()
    {
        await using var app = await AppBundle.StartAsync(env, output);
        await using var tone = await ToneSource.StartAsync(env);
        await app.Json("master", "gain", MasterDb.ToString(Invariant));

        // A file is open before the capture; stopping the capture brings it back.
        var loaded = (await app.Json("load", Where.TestTrack(3))).GetProperty("track").Deserialize<TrackWire>(CommandJson.Options)!;
        await app.WaitForStatus(s => s == PlayerStatus.Ready || s == PlayerStatus.Paused || s == PlayerStatus.Playing, "the file track", 120);
        await app.Json("pause");

        var sources = (await app.Json("capture", "sources")).Deserialize<CaptureSourcesResult>(CommandJson.Options)!;
        Assert.True(sources.App.Supported, sources.App.Reason);
        Assert.Contains(sources.Sources, s => s.Kind == "app" && s.Name == "afplay");
        Assert.Equal("granted", sources.SystemAudioPermission);

        var started = (await app.Json("capture", "start", "--app", "afplay", "--keep-stems")).Deserialize<CaptureStartResult>(CommandJson.Options)!;
        Assert.Equal("app", started.Kind);
        Assert.True(started.SourceMuted, "the original must be silenced while it is captured");
        Assert.InRange(started.DelaySeconds, 8.0, 9.5);
        Measurements.Record(output, $"capture --app afplay: delay {started.DelaySeconds:0.000} s, source muted {started.SourceMuted}");

        try
        {
            // The delayed copy is audible at the master after about the delay, and not before.
            var clock = Stopwatch.StartNew();
            double maxBefore = await app.MaxMasterFor(TimeSpan.FromSeconds(started.DelaySeconds - 2.5));
            Assert.True(maxBefore < 1e-5, $"audio reached the master {clock.Elapsed.TotalSeconds:0.0} s in, before the delay of {started.DelaySeconds:0.0} s ({maxBefore})");
            double maxAfter = await app.MaxMasterFor(TimeSpan.FromSeconds(5.5));
            double expected = ToneAmplitude * Math.Pow(10, MasterDb / 20);
            Assert.InRange(maxAfter, expected * 0.3, expected * 3);
            Measurements.Record(output, $"master peak after the delay {maxAfter:0.000000} (tone -20 dBFS at {MasterDb} dB master is {expected:0.000000})");

            var live = await app.LiveBlock();
            Assert.Equal("afplay", live.GetProperty("source").GetString());
            Assert.Equal(0, live.GetProperty("lateWindows").GetInt64());
            await Task.Delay(3000);

            // The app quits: the capture says so and keeps going. It starts again (a new process id): the capture follows it.
            tone.Stop();
            await app.WaitForNotice("sourceQuit", 10);
            await tone.RestartAsync();
            await app.WaitForNotice("formatChanged", 10, containing: "playing again");
            await Task.Delay(4000);
            Assert.Equal(PlayerStatus.Playing, (await app.Status()).Status);
        }
        finally
        {
            tone.Stop();
        }

        var stopped = (await app.Json("capture", "stop")).Deserialize<CaptureStopResult>(CommandJson.Options)!;
        Assert.Equal(loaded.Id, stopped.RestoredTrack);
        Assert.NotNull(stopped.Kept);
        Assert.Equal(0, stopped.LateWindows);
        Assert.InRange(stopped.SecondsCaptured, 14, 60);
        Assert.Equal(loaded.Id, (await app.Status()).Track?.Id);

        // The recorded session holds the tone at its level (both sound and silence of the restart are in it; measure the first seconds).
        double amplitude = await app.SessionToneAmplitude(stopped.Kept!.Id, fromSecond: 1, seconds: 8);
        Measurements.Record(output, $"recorded session: tone amplitude {amplitude:0.0000} (source {ToneAmplitude}), {stopped.SecondsCaptured:0.0} s captured, {stopped.LateWindows} late windows");
        Assert.InRange(amplitude, ToneAmplitude * 0.7, ToneAmplitude * 1.3);
        await app.AssertNoTapsLeft();
    }

    [Fact]
    public async Task Capturing_the_whole_system_records_the_tone_and_excludes_this_apps_own_playback()
    {
        await using var app = await AppBundle.StartAsync(env, output);
        await using var tone = await ToneSource.StartAsync(env);
        await app.Json("master", "gain", MasterDb.ToString(Invariant));

        var sources = (await app.Json("capture", "sources")).Deserialize<CaptureSourcesResult>(CommandJson.Options)!;
        Assert.Contains(sources.Sources, s => s.Kind == "system");

        var started = (await app.Json("capture", "start", "--system", "--keep-stems")).Deserialize<CaptureStartResult>(CommandJson.Options)!;
        Assert.Equal("system", started.Kind);
        Assert.True(started.SourceMuted);
        try
        {
            // The session plays its own delayed audio into the speakers. Had the capture not excluded this app, that audio
            // would be captured and fed back (and muted); the master would then ring. It must instead just play the tone.
            await Task.Delay(TimeSpan.FromSeconds(started.DelaySeconds + 1));
            double max = await app.MaxMasterFor(TimeSpan.FromSeconds(4));
            Assert.True(max > 1e-5, "nothing reached the master after the delay");
            Assert.Equal(PlayerStatus.Playing, (await app.Status()).Status);
        }
        finally
        {
            tone.Stop();
        }

        var stopped = (await app.Json("capture", "stop")).Deserialize<CaptureStopResult>(CommandJson.Options)!;
        Assert.NotNull(stopped.Kept);
        Assert.Equal(0, stopped.LateWindows);
        double amplitude = await app.SessionToneAmplitude(stopped.Kept!.Id, fromSecond: 1, seconds: 6);
        Measurements.Record(output, $"system session: tone amplitude {amplitude:0.0000} (source {ToneAmplitude}), {stopped.SecondsCaptured:0.0} s captured");
        // Other apps may be playing too: the tone must be there at full level, anything else only adds.
        Assert.InRange(amplitude, ToneAmplitude * 0.6, ToneAmplitude * 3);
        await app.AssertNoTapsLeft();
    }

    [Fact]
    public async Task Capturing_an_input_device_runs_a_session_without_a_prompt_when_the_microphone_is_already_allowed()
    {
        await using var app = await AppBundle.StartAsync(env, output);
        await app.Json("master", "gain", MasterDb.ToString(Invariant));
        var sources = (await app.Json("capture", "sources")).Deserialize<CaptureSourcesResult>(CommandJson.Options)!;
        var input = sources.Sources.FirstOrDefault(s => s.Kind == "input");
        if (input is null) Assert.Skip("this Mac has no input device");
        if (sources.MicrophonePermission != "granted") Assert.Skip($"the microphone permission is {sources.MicrophonePermission}; this run never opens a prompt");

        var started = (await app.Json("capture", "start", "--input", input.Name)).Deserialize<CaptureStartResult>(CommandJson.Options)!;
        Assert.Equal("input", started.Kind);
        await Task.Delay(8000);
        Assert.Equal(PlayerStatus.Playing, (await app.Status()).Status);
        var stopped = (await app.Json("capture", "stop")).Deserialize<CaptureStopResult>(CommandJson.Options)!;
        Assert.InRange(stopped.SecondsCaptured, 6, 30);
        Assert.Equal(0, stopped.LateWindows);
        Measurements.Record(output, $"input capture ({input.Name}): {stopped.SecondsCaptured:0.0} s, {stopped.LateWindows} late windows");
        await app.AssertNoTapsLeft();
    }

    /// <summary>
    /// A live session ends cleanly when the app is quit the normal way (the quit Sparkle's install-and-relaunch uses): the
    /// session that keeps its stems is written out as a complete library track, nothing lands in the crash log, and no tap
    /// is left. The quit is a quit Apple Event to this copy's pid (<c>NSRunningApplication.terminate</c>), which macOS
    /// delivers as <c>[NSApp terminate:]</c>, the same call Sparkle makes inside the app and the menu's Quit makes.
    /// </summary>
    [Fact]
    public async Task Quitting_the_app_normally_during_a_live_capture_writes_out_the_session_and_leaves_no_tap()
    {
        await using var app = await AppBundle.StartAsync(env, output);
        await using var tone = await ToneSource.StartAsync(env);
        await app.Json("master", "gain", MasterDb.ToString(Invariant));

        var started = (await app.Json("capture", "start", "--app", "afplay", "--keep-stems")).Deserialize<CaptureStartResult>(CommandJson.Options)!;
        Assert.True(started.SourceMuted, "the original must be silenced while it is captured");
        await Task.Delay(TimeSpan.FromSeconds(6));
        Assert.Equal(PlayerStatus.Playing, (await app.Status()).Status);

        string crashLog = Path.Combine(env.DataRoot, "logs", "crash.log");
        long before = File.Exists(crashLog) ? new FileInfo(crashLog).Length : 0;
        var took = await app.QuitNormallyAsync(TimeSpan.FromSeconds(60));
        Measurements.Record(output, $"quit during a live capture: the app was gone {Measurements.Seconds(took.TotalSeconds)} after the quit event");

        string written = "";
        if (File.Exists(crashLog))
        {
            using var stream = new FileStream(crashLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (stream.Length > before) stream.Seek(before, SeekOrigin.Begin); // the log may have rolled over; then read it all
            written = await new StreamReader(stream).ReadToEndAsync();
        }
        Assert.DoesNotContain($"pid {app.Pid},", written);

        // The kept session is a whole track: meta.json, the samples, every chunk ready, and no writer lock left behind.
        var tracks = Directory.GetDirectories(app.Library).Where(d => File.Exists(Path.Combine(d, "meta.json"))).ToList();
        var track = Assert.Single(tracks);
        Assert.True(File.Exists(Path.Combine(track, "stems.i16")), "the session has no stems.i16");
        Assert.False(File.Exists(Path.Combine(track, "writer.lock")), "the session's writer.lock was left behind");
        using var meta = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(track, "meta.json")));
        double seconds = meta.RootElement.GetProperty("num_samples").GetInt64() / 44100.0;
        Assert.True(seconds >= 3, $"the session holds only {seconds:0.0} s");
        Assert.All(meta.RootElement.GetProperty("chunks_ready").EnumerateArray(), c => Assert.True(c.GetBoolean(), "a chunk of the session is not ready"));
        Measurements.Record(output, $"session written out at quit: {seconds:0.0} s");
        await app.AssertNoTapsLeft();
    }

    // ------------------------------------------------------------------------------------------ helpers

    /// <summary><c>Stem Splitter.app</c> started with <c>open</c> on temporary roots, and the command line pointed at it.</summary>
    internal sealed class AppBundle : IAsyncDisposable
    {
        private const string Process_ = "Stem Splitter.app/Contents/MacOS/StemSplitter.App";
        private static readonly Dictionary<string, string> Tier = new() { ["STEM_TIER"] = "gpu" };

        private readonly IntegrationEnvironment _env;
        private readonly ITestOutputHelper _out;
        private readonly string _library;
        private readonly int _pid;

        /// <summary>The app's process id.</summary>
        public int Pid => _pid;

        private readonly IReadOnlyDictionary<string, string>? _cliEnvironment;

        private AppBundle(IntegrationEnvironment env, ITestOutputHelper output, string library, int pid, IReadOnlyDictionary<string, string>? cliEnvironment)
        {
            _cliEnvironment = cliEnvironment;
            _env = env;
            _out = output;
            _library = library;
            _pid = pid;
        }

        public static string Bundle { get; } = Path.Combine(Where.Native, "artifacts", "Stem Splitter.app");
        public static string TapCtl { get; } = Path.Combine(Where.Native, "artifacts", "stemcapture", "tapctl");

        /// <param name="appEnvironment">Extra variables for the app itself (<c>STEM_LIVE_TRACE</c> turns on the live timing trace).</param>
        public static async Task<AppBundle> StartAsync(IntegrationEnvironment env, ITestOutputHelper output, IReadOnlyDictionary<string, string>? appEnvironment = null, bool forceGpuTier = true)
        {
            Assert.True(Directory.Exists(Bundle), $"{Bundle} is missing. Run native/build/make-app.sh first.");
            Assert.True(File.Exists(TapCtl), $"{TapCtl} is missing. Run native/shim/stemcapture-mac/build.sh first.");
            await ReapAsync(); // never start on top of a leftover tap
            string library = env.NewFolder("lib");
            string logs = env.NewFolder("applog");
            // Never signal a process this test did not start: the owner may have their own copy of the same bundle open. The copy
            // launched here carries a unique marker in its environment, and only a process that shows the marker is ever taken as ours.
            string marker = Guid.NewGuid().ToString("N");

            var open = new ProcessStartInfo("/usr/bin/open");
            var arguments = new List<string>
            {
                "-n", "-g",
                "--env", "STEM_DATA_DIR=" + env.DataRoot, "--env", "STEM_CACHE_DIR=" + library,
                "--stdout", Path.Combine(logs, "out.txt"), "--stderr", Path.Combine(logs, "err.txt"),
            };
            if (forceGpuTier) { arguments.Add("--env"); arguments.Add("STEM_TIER=gpu"); }
            if (appEnvironment is not null) foreach (var (name, value) in appEnvironment) { arguments.Add("--env"); arguments.Add(name + "=" + value); }
            arguments.Add("--env"); arguments.Add(MarkerVariable + "=" + marker);
            arguments.Add(Bundle);
            foreach (string a in arguments) open.ArgumentList.Add(a);
            using (var p = System.Diagnostics.Process.Start(open)!) await p.WaitForExitAsync();

            var watch = Stopwatch.StartNew();
            int pid = 0;
            while (watch.Elapsed < TimeSpan.FromSeconds(60) && pid == 0) { pid = Pids(marker).FirstOrDefault(); await Task.Delay(200); }
            Assert.True(pid != 0, "the app did not start");
            var app = new AppBundle(env, output, library, pid, forceGpuTier ? Tier : null) { LogFolder = logs, _marker = marker };
            try
            {
                while (true)
                {
                    var status = await CliProcess.RunAsync(library, env.DataRoot, forceGpuTier ? Tier : null, TimeSpan.FromSeconds(60), "status", "--json");
                    if (status.Exit == 0) break;
                    if (watch.Elapsed > TimeSpan.FromSeconds(180)) Assert.Fail($"the app did not open its control socket in 180 s: {status.Err}");
                    await Task.Delay(500);
                }
            }
            catch
            {
                await app.DisposeAsync();
                throw;
            }
            Measurements.Record(output, $"Stem Splitter.app (pid {pid}) ready {Measurements.Seconds(watch.Elapsed.TotalSeconds)} after open");
            return app;
        }

        private const string MarkerVariable = "STEM_TEST_MARKER";
        private string _marker = "";

        /// <summary>Processes running the bundle's binary whose environment carries <paramref name="marker"/>: the copies this test started and no others.</summary>
        private static List<int> Pids(string marker)
        {
            var psi = new ProcessStartInfo("/usr/bin/pgrep", new[] { "-f", Process_ }) { RedirectStandardOutput = true };
            using var p = System.Diagnostics.Process.Start(psi)!;
            string text = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).Where(pid => CarriesMarker(pid, marker)).ToList();
        }

        /// <summary>True when the process's environment (as <c>ps eww</c> shows it) holds the marker this test launched its copy with.</summary>
        private static bool CarriesMarker(int pid, string marker)
        {
            if (marker.Length == 0) return false;
            var psi = new ProcessStartInfo("/bin/ps", new[] { "eww", "-p", pid.ToString(CultureInfo.InvariantCulture) }) { RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = System.Diagnostics.Process.Start(psi)!;
            string text = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return text.Contains(MarkerVariable + "=" + marker, StringComparison.Ordinal);
        }

        public async Task<JsonElement> Json(params string[] args)
        {
            var result = await CliProcess.RunAsync(_library, _env.DataRoot, _cliEnvironment, TimeSpan.FromSeconds(180), args.Append("--json").ToArray());
            Assert.True(result.Exit == 0, $"stem-splitter {string.Join(' ', args)} exited {result.Exit}: {result.Err.Trim()} {result.Out.Trim()}");
            return JsonDocument.Parse(result.Out).RootElement.Clone();
        }

        public async Task<PlayerSnapshotWire> Status() => (await Json("status")).Deserialize<PlayerSnapshotWire>(CommandJson.Options)!;

        /// <summary>Copies the app's stdout and stderr files into <paramref name="folder"/>, for a run that went wrong.</summary>
        public string LogFolder { get; private set; } = "";

        public void KeepLogs(string folder)
        {
            Directory.CreateDirectory(folder);
            string logs = LogFolder;
            foreach (string name in new[] { "out.txt", "err.txt" })
                if (File.Exists(Path.Combine(logs, name))) File.Copy(Path.Combine(logs, name), Path.Combine(folder, "app-" + name), overwrite: true);
        }

        public async Task<JsonElement> LiveBlock() => (await Json("status")).GetProperty("live");

        public async Task WaitForStatus(Func<PlayerStatus, bool> condition, string what, double seconds)
        {
            var watch = Stopwatch.StartNew();
            while (!condition((await Status()).Status))
            {
                if (watch.Elapsed.TotalSeconds > seconds) Assert.Fail($"timed out after {seconds:0} s waiting for {what}");
                await Task.Delay(300);
            }
        }

        /// <summary>Waits for the live block's notice of this kind (and text, when given).</summary>
        public async Task WaitForNotice(string kind, double seconds, string? containing = null)
        {
            var watch = Stopwatch.StartNew();
            string? seen = null;
            while (watch.Elapsed.TotalSeconds < seconds)
            {
                var live = await LiveBlock();
                if (live.TryGetProperty("noticeKind", out var k) && k.GetString() == kind
                    && live.TryGetProperty("notice", out var n) && n.GetString() is { } text && (containing is null || text.Contains(containing)))
                    return;
                seen = live.TryGetProperty("notice", out var n2) ? n2.GetString() : null;
                await Task.Delay(300);
            }
            Assert.Fail($"no {kind} notice within {seconds:0} s (the last notice was: {seen ?? "none"})");
        }

        /// <summary>The highest master peak seen while polling the levels for this long.</summary>
        public async Task<double> MaxMasterFor(TimeSpan duration)
        {
            double max = 0;
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < duration)
            {
                max = Math.Max(max, (await Json("levels")).GetProperty("master").GetDouble());
                Assert.True(max < 0.0316, $"the master reached {max:0.0000}, above -30 dBFS; stopping before it gets louder");
            }
            return max;
        }

        /// <summary>Exports the session's stems and measures the 440 Hz tone in their sum, as a linear amplitude.</summary>
        public async Task<double> SessionToneAmplitude(string trackId, double fromSecond, double seconds)
        {
            string folder = _env.NewFolder("export");
            await Json("export", trackId, "-o", folder);
            var stems = Directory.GetFiles(folder, "*.wav", SearchOption.AllDirectories);
            Assert.Equal(Stems.Length, stems.Length);
            double[]? sum = null;
            foreach (string path in stems)
            {
                var (rate, left) = ReadWavLeft(path);
                Assert.Equal(44100, rate);
                sum ??= new double[left.Length];
                for (int i = 0; i < Math.Min(sum.Length, left.Length); i++) sum[i] += left[i];
            }
            int from = (int)(fromSecond * 44100), count = (int)Math.Min(seconds * 44100, sum!.Length - from);
            Assert.True(count > 44100, $"the session holds only {sum.Length / 44100.0:0.0} s");
            return Goertzel(sum.AsSpan(from, count), ToneHz, 44100);
        }

        public async Task AssertNoTapsLeft()
        {
            var list = await CliProcessLike(TapCtl, "list", "net.iadev");
            Assert.True(list.Contains("0 public taps"), "a capture tap was left behind:\n" + list);
        }

        private static async Task<string> CliProcessLike(string file, params string[] args)
        {
            var psi = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string a in args) psi.ArgumentList.Add(a);
            using var p = System.Diagnostics.Process.Start(psi)!;
            string text = await p.StandardOutput.ReadToEndAsync();
            await p.WaitForExitAsync();
            return text;
        }

        /// <summary>Destroys any public tap this app's name is on (there should be none; private taps cannot be seen).</summary>
        private static async Task ReapAsync() => await CliProcessLike(TapCtl, "reap", "net.iadev");

        /// <summary>The library folder (STEM_CACHE_DIR) this copy was started with.</summary>
        public string Library => _library;

        private bool _quit;

        private static bool ProcessExists(int pid)
        {
            try
            {
                using var p = System.Diagnostics.Process.GetProcessById(pid);
                return !p.HasExited;
            }
            catch (ArgumentException) { return false; }
        }

        /// <summary>
        /// Quits this copy the way a person or Sparkle does: a quit Apple Event to its pid (<c>NSRunningApplication.terminate</c>,
        /// which needs no Automation permission), not a signal. Waits for the process to end and returns how long it took.
        /// </summary>
        public async Task<TimeSpan> QuitNormallyAsync(TimeSpan limit)
        {
            Assert.True(CarriesMarker(_pid, _marker), $"pid {_pid} is no longer the app this test started");
            using var process = System.Diagnostics.Process.GetProcessById(_pid);
            string script = "ObjC.import('AppKit'); var a = $.NSRunningApplication.runningApplicationWithProcessIdentifier("
                + _pid.ToString(CultureInfo.InvariantCulture) + "); a.isNil() ? 'gone' : (a.terminate ? 'sent' : 'refused')";
            var watch = Stopwatch.StartNew();
            string answer = (await CliProcessLike("/usr/bin/osascript", "-l", "JavaScript", "-e", script)).Trim();
            Assert.True(answer == "sent", $"the quit event was not delivered ({answer})");
            _quit = true;
            using var cts = new CancellationTokenSource(limit);
            try { await process.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { Assert.Fail($"the app was still running {limit.TotalSeconds:0} s after the quit event"); }
            return watch.Elapsed;
        }

        public async ValueTask DisposeAsync()
        {
            if (_quit && !ProcessExists(_pid))
            {
                await ReapAsync();
                return;
            }
            // Whatever state the test left: stop a running capture first so the source is released, then quit the app.
            try { await CliProcess.RunAsync(_library, _env.DataRoot, _cliEnvironment, TimeSpan.FromSeconds(60), "capture", "stop"); }
            catch (Exception ex) when (ex is Xunit.Sdk.XunitException or InvalidOperationException) { _out.WriteLine("stopping the capture at cleanup: " + ex.Message); }
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById(_pid);
                // Only ever the copy this test launched: the pid must still carry the marker (it could have been reused, and the owner may have their own copy open).
                if (!CarriesMarker(_pid, _marker)) { _out.WriteLine($"pid {_pid} is no longer the app this test started; leaving it alone"); await ReapAsync(); return; }
                using (var term = System.Diagnostics.Process.Start("/bin/kill", $"-TERM {_pid}")) await term!.WaitForExitAsync();
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                try { await process.WaitForExitAsync(cts.Token); }
                catch (OperationCanceledException) { process.Kill(); await process.WaitForExitAsync(); }
            }
            catch (ArgumentException) { /* already gone */ }
            await ReapAsync();
            string list = await CliProcessLike(TapCtl, "list", "net.iadev");
            if (!list.Contains("0 public taps")) _out.WriteLine("WARNING: taps left after the run:\n" + list);
        }
    }

    /// <summary><c>afplay</c> playing the test tone, which the test can stop and start again (a new process id each time).</summary>
    internal sealed class ToneSource : IAsyncDisposable
    {
        private readonly string _file;
        private Process? _process;

        private ToneSource(string file) => _file = file;

        public static async Task<ToneSource> StartAsync(IntegrationEnvironment env)
        {
            string folder = env.NewFolder("tone");
            string file = Path.Combine(folder, "tone440.wav");
            var psi = new ProcessStartInfo("ffmpeg") { RedirectStandardError = true };
            // sine's own amplitude is 1/8 (-18 dBFS); -2 dB more makes the -20 dBFS the tests assume.
            foreach (string a in new[] { "-v", "error", "-y", "-f", "lavfi", "-i", "sine=frequency=440:duration=90:sample_rate=44100", "-af", "volume=-2dB,pan=stereo|c0=c0|c1=c0", file })
                psi.ArgumentList.Add(a);
            using (var p = Process.Start(psi)!)
            {
                string err = await p.StandardError.ReadToEndAsync();
                await p.WaitForExitAsync();
                Assert.True(p.ExitCode == 0, "ffmpeg could not make the tone: " + err);
            }
            var tone = new ToneSource(file);
            await tone.RestartAsync();
            return tone;
        }

        public async Task RestartAsync()
        {
            Stop();
            _process = Process.Start(new ProcessStartInfo("/usr/bin/afplay", _file));
            await Task.Delay(1500); // it becomes a Core Audio client a moment after it starts
        }

        public void Stop()
        {
            if (_process is { HasExited: false }) { _process.Kill(); _process.WaitForExit(); }
            _process?.Dispose();
            _process = null;
        }

        public ValueTask DisposeAsync()
        {
            Stop();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>The left channel of a 16-bit PCM WAV as -1..1 doubles, and its rate.</summary>
    private static (int Rate, double[] Left) ReadWavLeft(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        int pos = 12, channels = 0, rate = 0;
        while (pos + 8 <= bytes.Length)
        {
            string id = System.Text.Encoding.ASCII.GetString(bytes, pos, 4);
            int size = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(pos + 4));
            if (id == "fmt ")
            {
                channels = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(pos + 10));
                rate = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(pos + 12));
            }
            else if (id == "data")
            {
                int frames = size / (2 * channels);
                var left = new double[frames];
                for (int i = 0; i < frames; i++) left[i] = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(pos + 8 + i * channels * 2)) / 32768.0;
                return (rate, left);
            }
            pos += 8 + size + (size & 1);
        }
        throw new InvalidDataException(path + " has no data chunk");
    }

    /// <summary>The amplitude of one frequency in a block of samples (a sine of amplitude A at that frequency gives A).</summary>
    private static double Goertzel(ReadOnlySpan<double> samples, double hz, double rate)
    {
        double w = 2 * Math.PI * hz / rate, coeff = 2 * Math.Cos(w), s1 = 0, s2 = 0;
        foreach (double x in samples)
        {
            double s = x + coeff * s1 - s2;
            s2 = s1;
            s1 = s;
        }
        double power = s1 * s1 + s2 * s2 - coeff * s1 * s2;
        return 2 * Math.Sqrt(Math.Max(0, power)) / samples.Length;
    }
}
