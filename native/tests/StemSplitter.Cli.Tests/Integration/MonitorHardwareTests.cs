#pragma warning disable xUnit1051 // hardware tests: a cancelled test run is handled by the timeouts below
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Core.Tests.Live;
using StemSplitter.Platform.Audio;
using StemSplitter.Tests;

namespace StemSplitter.Cli.Tests.Integration;

/// <summary>
/// M20 part B: monitoring and recording on real devices, through the app bundle (the microphone permission belongs to the
/// bundle, so a test process never opens an input). The input is the Scarlett 2i2; the app's output is set (in the test's own
/// data root) to the Mac Studio Speakers, so input and output are separate devices, which is the case M18 could only guess at.
/// Everything is quiet: the master is at -45 dB and the monitor at 0 dB behind it, and the one test that plays sound out of the
/// Scarlett (the loopback probe) plays 3 seconds of clicks at -30 dBFS.
/// </summary>
[Hardware]
[Collection("m12-native")]
public class MonitorHardwareTests(IntegrationEnvironment env, ITestOutputHelper output)
{
    private const string InputName = "Scarlett 2i2 USB";
    private const string OutputName = "Mac Studio Speakers";
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    [Fact(Timeout = 5 * 60 * 1000)]
    public async Task Whether_the_scarletts_input_hears_its_own_output_loopback_probe()
    {
        await using var app = await CaptureHardwareTests.AppBundle.StartAsync(env, output);
        if (!await UseSeparateDevices(app)) Assert.Skip($"{InputName} or {OutputName} is not here");
        await app.Json("master", "gain", "-45");
        var set = (await app.Json("monitor", "set", "on", "--device", InputName, "--gain-db", "0")).Deserialize<MonitorSetResult>(CommandJson.Options)!;
        if (set.Microphone != "granted") Assert.Skip($"the microphone permission is {set.Microphone}; this run never opens a prompt");

        double floor = await MaxMonitorFor(app, TimeSpan.FromSeconds(3));
        double heard = 0;
        await using (var engine = new MiniAudioEngine())
        {
            var device = engine.Devices(DeviceKind.Output).First(d => d.Name == InputName);
            engine.Open(new AudioEngineConfig(device.Id, null, 4));
            engine.Start();
            var feeding = Task.Run(async () =>
            {
                // 3 s of clicks every 0.25 s at -30 dBFS on stem 0.
                var click = ClickTrack.Click(0.0316);
                var all = new float[3 * 44100 * 8];
                for (int c = 0; c < 12; c++)
                    for (int i = 0; i < click.Length; i++) { all[(c * 11025 + i) * 8] = click[i]; all[(c * 11025 + i) * 8 + 1] = click[i]; }
                int written = 0;
                while (written < all.Length / 8)
                {
                    written += engine.Write(all.AsSpan(written * 8, Math.Min(4410, all.Length / 8 - written) * 8), 0);
                    await Task.Delay(20);
                }
            });
            heard = await MaxMonitorFor(app, TimeSpan.FromSeconds(3.5));
            await feeding;
            engine.Stop();
            engine.Close();
        }
        double after = await MaxMonitorFor(app, TimeSpan.FromSeconds(1));
        bool loopback = heard > Math.Max(0.01, 5 * floor);
        Measurements.Record(output, $"loopback probe: {InputName} input peak {floor:0.00000} before, {heard:0.00000} while a -30 dBFS (0.0316) click train played out of its own output, {after:0.00000} after; " +
            (loopback ? "a loopback IS connected" : "NO loopback is connected: the input does not hear the output"));
        await app.Json("monitor", "set", "off");
        await app.AssertNoTapsLeft();
    }

    [Fact(Timeout = 8 * 60 * 1000)]
    public async Task Monitoring_and_recording_during_a_live_session_on_separate_real_devices()
    {
        string folder = Directory.CreateDirectory(Path.Combine(Where.Native, "artifacts", "gate", "live-delay")).FullName;
        string tracePath = Path.Combine(folder, "monitor-trace.txt");
        await using (var host = await RunningHost.StartAsync(env, fakeAudioDevice: true, cwd: env.NewFolder("cwd")))
        {
            var model = host.App.Host.Get<StemSplitter.Core.Engine.IWindowModel>();
            await host.App.Host.Get<StemSplitter.Core.Hardware.TierCalibrator>().EnsureAsync(model);
        }
        string clicks = ClickTrack.Write(env.NewFolder("clicks"), "clicks.wav", leadSeconds: 4, intervalSeconds: 1, count: 110);
        double outputLatency = await DeviceFacts.OutputLatencySecondsAsync(null);

        string recordings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "Stem Splitter");
        bool madeRecordings = !Directory.Exists(recordings);
        await using var app = await CaptureHardwareTests.AppBundle.StartAsync(env, output,
            new Dictionary<string, string> { ["STEM_LIVE_TRACE"] = tracePath }, forceGpuTier: false);
        if (!await UseSeparateDevices(app)) Assert.Skip($"{InputName} or {OutputName} is not here");
        await app.Json("master", "gain", "-45");
        // The speakers' own latency (the app's output is the speakers, whatever the system default is).
        var speakers = (await app.Json("devices", "list", "--kind", "output")).Deserialize<DevicesResult>(CommandJson.Options)!.Devices.First(d => d.Name == OutputName);
        outputLatency = await DeviceFacts.OutputLatencySecondsAsync(speakers.Id);
        var afplay = await DeviceFacts.PlayAsync(clicks);
        string? recorded = null;
        try
        {
            var started = (await app.Json("capture", "start", "--app", "afplay")).Deserialize<CaptureStartResult>(CommandJson.Options)!;
            double stated = started.DelaySeconds;
            Measurements.Record(output, $"monitor session: stated D {stated:0.000} s, output {OutputName} latency {outputLatency * 1000:0.0} ms, input {InputName}");
            var clock = Stopwatch.StartNew();
            var hows = new List<string> { "start" };

            await LiveDelayHardwareTests.Idle(app, clock, 22);
            long underrunsBefore = (await app.Status()).Underruns;
            var set = (await app.Json("monitor", "set", "on", "--device", InputName, "--gain-db", "-20")).Deserialize<MonitorSetResult>(CommandJson.Options)!;
            if (set.Microphone != "granted") Assert.Skip($"the microphone permission is {set.Microphone}; this run never opens a prompt");
            hows.Add("monitor on");
            Assert.True(set.On);
            await LiveDelayHardwareTests.Idle(app, clock, 28);
            var snapshot = await app.Status();
            Assert.Equal(PlayerStatus.Playing, snapshot.Status);
            Assert.True(snapshot.Monitor?.On, "the snapshot should say monitoring is on");
            double inputPeak = await MaxMonitorFor(app, TimeSpan.FromSeconds(2));
            Measurements.Record(output, $"monitor on during the live session: input peak {inputPeak:0.00000} (the interface's noise floor with nothing plugged in is about 0.001), playing, {(await app.Status()).Underruns - underrunsBefore} underruns since");
            Assert.True(inputPeak > 0, "no input reached the monitor");

            // A recording with monitoring on shifts the stems by the output latency plus the input latency.
            var recStart = (await app.Json("record", "start", "--label", "m20 live")).Deserialize<RecordResult>(CommandJson.Options)!;
            await LiveDelayHardwareTests.Idle(app, clock, 50);
            var recStop = (await app.Json("record", "stop")).Deserialize<RecordResult>(CommandJson.Options)!;
            recorded = recStop.Path;
            Measurements.Record(output, $"recording during live, monitor on, separate devices: {recStop.Seconds:0.00} s, aligned {recStop.Aligned}, shift {recStop.ShiftMs:0.0} ms (device reported: output latency {outputLatency * 1000:0.0} ms plus the input device's buffer), warnings: {string.Join(" | ", recStop.Warnings ?? [])}");
            Assert.True(recStop.Aligned, "a recording with monitoring on should be aligned");

            await app.Json("monitor", "set", "off");
            hows.Add("monitor off");
            await LiveDelayHardwareTests.Idle(app, clock, 70);

            var stopped = (await app.Json("capture", "stop")).Deserialize<CaptureStopResult>(CommandJson.Options)!;
            Assert.Equal(0, stopped.LateWindows);
            long underruns = (await app.Status()).Underruns;
            Measurements.Record(output, $"monitor session: {stopped.SecondsCaptured:0.0} s captured, late windows {stopped.LateWindows}, underruns {underruns}");

            // The recorded file: clicks in the stems, one a second, none missing or doubled.
            Assert.NotNull(recorded);
            string copy = Path.Combine(folder, "monitor-recording.wav");
            File.Copy(recorded!, copy, overwrite: true);
            var onsets = WavClicks.Find(copy, threshold: 0.0008, quietSeconds: 0.5);
            var gaps = onsets.Zip(onsets.Skip(1), (a, b) => (b - a) / 44100.0).ToList();
            Measurements.Record(output, $"recording: {onsets.Count} clicks, spacing {(gaps.Count > 0 ? gaps.Min() : double.NaN):0.0000} to {(gaps.Count > 0 ? gaps.Max() : double.NaN):0.0000} s (the track has one a second)");
            Assert.True(onsets.Count >= 10, $"only {onsets.Count} clicks in the recording");
            // Each onset is where the separated click first crosses a threshold, which moves a few ms with where the model's window fell; the mean spacing is the exact test of no click missing or doubled.
            Assert.All(gaps, g => Assert.InRange(g, 0.95, 1.05));
            Assert.InRange((onsets[^1] - onsets[0]) / 44100.0 / (onsets.Count - 1), 0.998, 1.002);

            var analysis = LiveTraceAnalysis.Load(tracePath);
            var played = analysis.Clicks(outputLatency);
            File.WriteAllText(Path.Combine(folder, "monitor.json"), LiveDelayReport.From("monitor", analysis, stated, outputLatency, played, hows).ToJson());
            LiveDelayHardwareTests.WriteClicks(Path.Combine(folder, "monitor-clicks.csv"), played);
            LiveDelayHardwareTests.Report(output, analysis, stated, outputLatency, played, hows);
            Assert.True(analysis.Segments().Count >= 3, "monitor on and off should each have reopened the audio at the live edge");
            await app.AssertNoTapsLeft();
        }
        finally
        {
            DeviceFacts.Stop(afplay);
            if (recorded is not null && File.Exists(recorded)) File.Delete(recorded);
            if (madeRecordings && Directory.Exists(recordings) && !Directory.EnumerateFileSystemEntries(recordings).Any()) Directory.Delete(recordings);
        }
    }

    // ------------------------------------------------------------------------------------------ helpers

    /// <summary>Points the app's output at the speakers (in the test's own settings), so input and output are two devices. False when either is missing.</summary>
    private static async Task<bool> UseSeparateDevices(CaptureHardwareTests.AppBundle app)
    {
        var outputs = (await app.Json("devices", "list", "--kind", "output")).Deserialize<DevicesResult>(CommandJson.Options)!;
        var inputs = (await app.Json("devices", "list", "--kind", "input")).Deserialize<DevicesResult>(CommandJson.Options)!;
        var speakers = outputs.Devices.FirstOrDefault(d => d.Name == OutputName);
        if (speakers is null || inputs.Devices.All(d => d.Name != InputName)) return false;
        await app.Json("settings", "set", "--output-device", speakers.Id);
        return true;
    }

    /// <summary>The highest monitor input peak the app reports while polling for this long.</summary>
    private static async Task<double> MaxMonitorFor(CaptureHardwareTests.AppBundle app, TimeSpan duration)
    {
        double max = 0;
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < duration) max = Math.Max(max, (await app.Json("levels")).GetProperty("monitor").GetDouble());
        return max;
    }

}

/// <summary>Finds the clicks in a 24-bit PCM WAV: the first frame above a threshold after some quiet.</summary>
internal static class WavClicks
{
    public static List<long> Find(string path, double threshold, double quietSeconds)
    {
        byte[] b = File.ReadAllBytes(path);
        int pos = 12, channels = 2, rate = 44100, bits = 24;
        while (pos + 8 <= b.Length)
        {
            string id = System.Text.Encoding.ASCII.GetString(b, pos, 4);
            int size = BitConverter.ToInt32(b, pos + 4);
            if (id == "fmt ") { channels = BitConverter.ToInt16(b, pos + 10); rate = BitConverter.ToInt32(b, pos + 12); bits = BitConverter.ToInt16(b, pos + 22); }
            else if (id == "data")
            {
                int bytes = bits / 8, frames = Math.Min(size, b.Length - pos - 8) / (bytes * channels);
                var onsets = new List<long>();
                long next = 0;
                for (int f = 0; f < frames; f++)
                {
                    int at = pos + 8 + f * bytes * channels;
                    int v = bytes == 3 ? ((b[at] << 8) | (b[at + 1] << 16) | (b[at + 2] << 24)) >> 8 : BitConverter.ToInt16(b, at);
                    double x = Math.Abs(v / (bytes == 3 ? 8388608.0 : 32768.0));
                    if (f < next || x < threshold) continue;
                    onsets.Add(f);
                    next = f + (long)(quietSeconds * rate);
                }
                return onsets;
            }
            pos += 8 + size + (size & 1);
        }
        throw new InvalidDataException(path + " has no data chunk");
    }
}
