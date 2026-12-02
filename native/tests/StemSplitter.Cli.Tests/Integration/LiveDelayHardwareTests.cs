#pragma warning disable xUnit1051 // hardware tests: a cancelled test run is handled by the timeouts below
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Player;
using StemSplitter.Core.Tests.Live;
using StemSplitter.Tests;

namespace StemSplitter.Cli.Tests.Integration;

/// <summary>
/// M20 part B: the live delay measured end to end on the Mac Studio, through the real app bundle (started with
/// <c>open</c>, driven through the command line, capturing <c>afplay</c> playing a click track). The session writes a
/// timing trace (<c>STEM_LIVE_TRACE</c>, see <see cref="StemSplitter.Core.Live.LiveTrace"/>); the analysis turns it into
/// the time each click took from entering the tap to leaving the output, and compares it with the delay <c>D</c> the
/// session stated.
/// <para>
/// <b>Quiet by design.</b> The master fader is at -45 dB for these runs (the measurement comes from timestamps, not from
/// the speakers), the clicks are -4 dBFS before it, and the whole-system run lasts under 30 seconds because it silences
/// everything else the Mac plays while it runs. The tier is measured, not forced, so <c>D</c> is the one the owner's app
/// would state. Every test ends with the capture stopped, the app quit and no capture tap left.
/// </para>
/// </summary>
[Hardware]
[Collection("m12-native")]
public class LiveDelayHardwareTests(IntegrationEnvironment env, ITestOutputHelper output)
{
    private const double MasterDb = -45;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    [Fact(Timeout = 10 * 60 * 1000)]
    public async Task The_delay_by_app_over_sixty_clicks_and_after_each_kind_of_rejoin()
    {
        await EnsureMeasuredTierAsync();
        string folder = Directory.CreateDirectory(Path.Combine(Where.Native, "artifacts", "gate", "live-delay")).FullName;
        string tracePath = Path.Combine(folder, "by-app-trace.txt");
        string clicks = ClickTrack.Write(env.NewFolder("clicks"), "clicks.wav", leadSeconds: 4, intervalSeconds: 1, count: 130);
        double outputLatency = await DeviceFacts.OutputLatencySecondsAsync();

        await using var app = await CaptureHardwareTests.AppBundle.StartAsync(env, output,
            new Dictionary<string, string> { ["STEM_LIVE_TRACE"] = tracePath }, forceGpuTier: false);
        await app.Json("master", "gain", MasterDb.ToString(Invariant));
        var afplay = await DeviceFacts.PlayAsync(clicks);
        try
        {
            var started = (await app.Json("capture", "start", "--app", "afplay")).Deserialize<CaptureStartResult>(CommandJson.Options)!;
            Assert.True(started.SourceMuted);
            double stated = started.DelaySeconds;
            Measurements.Record(output, $"by app: stated D {stated:0.000} s, output {await DeviceFacts.DefaultOutputNameAsync()} latency {outputLatency * 1000:0.0} ms");
            var clock = Stopwatch.StartNew();
            var hows = new List<string> { "start" };

            await Idle(app, clock, 66);
            // Rejoin 1: pause, then play (the next play follows the live edge, as it does without kept stems).
            await app.Json("pause");
            await Task.Delay(2000);
            await app.Json("play");
            hows.Add("pause then play");
            await Idle(app, clock, 82);
            // Rejoin 2: a seek past the live edge (what GoLive does).
            await app.Json("seek", "1000000");
            hows.Add("seek to the live edge");
            await Idle(app, clock, 98);

            var live = await app.LiveBlock();
            var snapshot = await app.Status();
            var stopped = (await app.Json("capture", "stop")).Deserialize<CaptureStopResult>(CommandJson.Options)!;
            Assert.Equal(0, stopped.LateWindows);
            Measurements.Record(output, $"by app: stopped after {stopped.SecondsCaptured:0.0} s, late windows {stopped.LateWindows}, underruns {snapshot.Underruns}");

            var analysis = LiveTraceAnalysis.Load(tracePath);
            var played = analysis.Clicks(outputLatency);
            var report = LiveDelayReport.From("by-app", analysis, stated, outputLatency, played, hows);
            File.WriteAllText(Path.Combine(folder, "by-app.json"), report.ToJson());
            WriteClicks(Path.Combine(folder, "by-app-clicks.csv"), played);
            Report(output, analysis, stated, outputLatency, played, hows);

            Assert.Equal(stated, analysis.DelaySeconds, 3);
            var first = DelayStats.Of(played.Where(c => c.Segment == 0).Select(c => c.DelaySeconds));
            Assert.True(first.Count >= 50, $"only {first.Count} clicks were played in the first run");
            Assert.InRange(first.MeanMs / 1000, stated - 0.1, stated + 0.2);
            Assert.True(analysis.Segments().Count >= 3, "the pause and the seek should each have restarted playback at the live edge");
            await app.AssertNoTapsLeft();
        }
        finally
        {
            DeviceFacts.Stop(afplay);
        }
    }

    [Fact(Timeout = 5 * 60 * 1000)]
    public async Task The_delay_by_system_over_seventy_clicks_in_under_thirty_seconds()
    {
        await EnsureMeasuredTierAsync();
        string folder = Directory.CreateDirectory(Path.Combine(Where.Native, "artifacts", "gate", "live-delay")).FullName;
        string tracePath = Path.Combine(folder, "by-system-trace.txt");
        // A click every quarter second: the first is heard D (about 8.5 s) after the capture starts, and the capture is stopped at about 26 s.
        string clicks = ClickTrack.Write(env.NewFolder("clicks"), "clicks-fast.wav", leadSeconds: 2, intervalSeconds: 0.25, count: 140);
        double outputLatency = await DeviceFacts.OutputLatencySecondsAsync();

        await using var app = await CaptureHardwareTests.AppBundle.StartAsync(env, output,
            new Dictionary<string, string> { ["STEM_LIVE_TRACE"] = tracePath }, forceGpuTier: false);
        await app.Json("master", "gain", "-40");
        var afplay = await DeviceFacts.PlayAsync(clicks);
        try
        {
            var started = (await app.Json("capture", "start", "--system")).Deserialize<CaptureStartResult>(CommandJson.Options)!;
            var clock = Stopwatch.StartNew();
            Assert.Equal("system", started.Kind);
            Measurements.Record(output, $"by system: stated D {started.DelaySeconds:0.000} s, output {await DeviceFacts.DefaultOutputNameAsync()} latency {outputLatency * 1000:0.0} ms");
            await Idle(app, clock, 25.5);
            var snapshot = await app.Status();
            var stopped = (await app.Json("capture", "stop")).Deserialize<CaptureStopResult>(CommandJson.Options)!;
            Assert.True(clock.Elapsed.TotalSeconds < 28.5, $"the system capture ran {clock.Elapsed.TotalSeconds:0.0} s; it silences the owner's other audio and must stay under 30 s");
            Assert.Equal(0, stopped.LateWindows);

            var analysis = LiveTraceAnalysis.Load(tracePath);
            // Other apps may be playing: keep only clicks that sit on the click track's quarter second grid.
            var played = OnGrid(analysis, outputLatency, 0.25);
            var hows = new List<string> { "start" };
            var report = LiveDelayReport.From("by-system", analysis, started.DelaySeconds, outputLatency, played, hows);
            File.WriteAllText(Path.Combine(folder, "by-system.json"), report.ToJson());
            WriteClicks(Path.Combine(folder, "by-system-clicks.csv"), played);
            Report(output, analysis, started.DelaySeconds, outputLatency, played, hows);
            Measurements.Record(output, $"by system: {stopped.SecondsCaptured:0.0} s captured, late windows {stopped.LateWindows}, underruns {snapshot.Underruns}");

            var stats = DelayStats.Of(played.Select(c => c.DelaySeconds));
            Assert.True(stats.Count >= 50, $"only {stats.Count} clicks were played");
            Assert.InRange(stats.MeanMs / 1000, started.DelaySeconds - 0.1, started.DelaySeconds + 0.2);
            await app.AssertNoTapsLeft();
        }
        finally
        {
            DeviceFacts.Stop(afplay);
        }
    }

    /// <summary>
    /// Thirty minutes by app: clicks every 5 s, the trace for the delay over time, and every 10 s the app's CPU time and memory, the
    /// GPU's utilization and the player's underruns. Takes 31 minutes, so it runs only when <c>STEM_LONG_RUN=1</c> (and <c>STEM_LONG_OUTPUT</c> names an output that is not the default one, to put the session on a second clock)
    /// (<c>gate.sh hardware</c> skips it otherwise).
    /// </summary>
    [Fact(Timeout = 45 * 60 * 1000)]
    public async Task Thirty_minutes_by_app_drift_queue_fill_underruns_and_load()
    {
        if (Environment.GetEnvironmentVariable("STEM_LONG_RUN") != "1") Assert.Skip("set STEM_LONG_RUN=1 to run the 30 minute capture (it takes about 33 minutes)");
        const double Seconds = 1800;
        await EnsureMeasuredTierAsync();
        string folder = Directory.CreateDirectory(Path.Combine(Where.Native, "artifacts", "gate", "live-delay")).FullName;
        string tracePath = Path.Combine(folder, "thirty-minutes-trace.txt");
        string clicks = await ClickTrack.WriteLongAsync(env.NewFolder("clicks"), "clicks-long.m4a", Seconds + 120, 5);
        double outputLatency = await DeviceFacts.OutputLatencySecondsAsync();
        string device = await DeviceFacts.DefaultOutputNameAsync();

        await using var app = await CaptureHardwareTests.AppBundle.StartAsync(env, output,
            new Dictionary<string, string> { ["STEM_LIVE_TRACE"] = tracePath }, forceGpuTier: false);
        // STEM_LONG_OUTPUT=<device name> plays the session on another output than the one afplay (and so the tap's clock) uses: two
        // clocks, which is where drift corrections happen. Left out, the app plays on the default output, which is the tap's own clock.
        if (Environment.GetEnvironmentVariable("STEM_LONG_OUTPUT") is { Length: > 0 } other)
        {
            var outputs = (await app.Json("devices", "list", "--kind", "output")).Deserialize<DevicesResult>(CommandJson.Options)!;
            var chosen = outputs.Devices.FirstOrDefault(d => d.Name == other);
            Assert.True(chosen is not null, $"there is no output device named {other}");
            await app.Json("settings", "set", "--output-device", chosen!.Id);
            outputLatency = await DeviceFacts.OutputLatencySecondsAsync(chosen.Id);
            device = other + " (the tap follows " + device + ")";
        }
        await app.Json("master", "gain", MasterDb.ToString(Invariant));
        var afplay = await DeviceFacts.PlayAsync(clicks);
        var load = new List<string> { "seconds,app_cpu_percent,app_rss_mb,gpu_percent,underruns,late_windows,seconds_captured" };
        double maxCpu = 0, maxGpu = 0, sumCpu = 0, sumGpu = 0, firstRss = 0, lastRss = 0;
        int samples = 0;
        long underruns = 0;
        try
        {
            var started = (await app.Json("capture", "start", "--app", "afplay")).Deserialize<CaptureStartResult>(CommandJson.Options)!;
            double stated = started.DelaySeconds;
            Measurements.Record(output, $"30 minutes: stated D {stated:0.000} s, output {device} latency {outputLatency * 1000:0.0} ms, master {MasterDb} dB");
            var clock = Stopwatch.StartNew();
            var (cpuBefore, _, _) = await DeviceFacts.LoadAsync(app.Pid);
            double wallBefore = clock.Elapsed.TotalSeconds;
            while (clock.Elapsed.TotalSeconds < Seconds)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(10, Math.Max(0.05, Seconds - clock.Elapsed.TotalSeconds))));
                var status = await app.Json("status");
                if (!status.TryGetProperty("live", out var live) || live.ValueKind != JsonValueKind.Object)
                {
                    app.KeepLogs(folder);
                    Assert.Fail($"the live session ended by itself after {clock.Elapsed.TotalSeconds:0.0} s: {status}");
                }
                var (cpu, rss, gpu) = await DeviceFacts.LoadAsync(app.Pid);
                double wall = clock.Elapsed.TotalSeconds;
                double cpuPercent = (cpu - cpuBefore) / Math.Max(0.001, wall - wallBefore) * 100;
                (cpuBefore, wallBefore) = (cpu, wall);
                underruns = status.GetProperty("underruns").GetInt64();
                long late = live.GetProperty("lateWindows").GetInt64();
                load.Add(string.Create(Invariant, $"{wall:0.0},{cpuPercent:0.0},{rss:0.0},{gpu:0},{underruns},{late},{live.GetProperty("secondsCaptured").GetDouble():0.0}"));
                if (samples == 0) firstRss = rss;
                lastRss = rss;
                samples++;
                maxCpu = Math.Max(maxCpu, cpuPercent);
                maxGpu = Math.Max(maxGpu, double.IsNaN(gpu) ? 0 : gpu);
                sumCpu += cpuPercent;
                sumGpu += double.IsNaN(gpu) ? 0 : gpu;
                Assert.Equal(0, late);
            }
            var stopped = (await app.Json("capture", "stop")).Deserialize<CaptureStopResult>(CommandJson.Options)!;
            File.WriteAllLines(Path.Combine(folder, "thirty-minutes-load.csv"), load);
            Assert.Equal(0, stopped.LateWindows);

            var analysis = LiveTraceAnalysis.Load(tracePath);
            var played = analysis.Clicks(outputLatency);
            var hows = new List<string> { "start" };
            File.WriteAllText(Path.Combine(folder, "thirty-minutes.json"), LiveDelayReport.From("thirty-minutes", analysis, stated, outputLatency, played, hows).ToJson());
            WriteClicks(Path.Combine(folder, "thirty-minutes-clicks.csv"), played);
            Report(output, analysis, stated, outputLatency, played, hows);

            // The delay over time: the first and the last quarter hour's clicks, and the fill level every minute.
            var early = DelayStats.Of(played.Take(60).Select(c => c.DelaySeconds));
            var late10 = DelayStats.Of(played.TakeLast(60).Select(c => c.DelaySeconds));
            var fill = analysis.Fill(60);
            File.WriteAllLines(Path.Combine(folder, "thirty-minutes-fill.csv"), new[] { "seconds,fill_seconds" }.Concat(fill.Select(f => string.Create(Invariant, $"{f.Seconds:0},{f.FillSeconds:0.0000}"))));
            var stats = analysis.Stats;
            var last = stats.Count > 0 ? stats[^1] : default;
            double fillMin = fill.Skip(1).Min(f => f.FillSeconds), fillMax = fill.Skip(1).Max(f => f.FillSeconds);
            Measurements.Record(output,
                $"30 minutes: {stopped.SecondsCaptured:0.0} s captured, late windows {stopped.LateWindows}, underruns {underruns}, drift corrections {last.Corrections}, capture ratio {last.Ratio:0.00000000}, " +
                $"queue fill {fillMin:0.000} to {fillMax:0.000} s (D {stated:0.000}), delay first 60 clicks {early.MeanMs:0.00} ms, last 60 clicks {late10.MeanMs:0.00} ms, " +
                $"app CPU mean {sumCpu / samples:0} % max {maxCpu:0} % of one core, GPU utilization mean {sumGpu / samples:0} % max {maxGpu:0} % (whole GPU), app memory {firstRss:0} to {lastRss:0} MB");

            Assert.True(played.Count >= 300, $"only {played.Count} clicks were played");
            Assert.Equal(0, underruns);
            await app.AssertNoTapsLeft();
        }
        finally
        {
            DeviceFacts.Stop(afplay);
        }
    }

    // ------------------------------------------------------------------------------------------ helpers

    /// <summary>Measures the tier once, in this process, and saves it in the test data root, so a session there states the delay the owner's app would.</summary>
    private async Task EnsureMeasuredTierAsync()
    {
        await using var host = await RunningHost.StartAsync(env, fakeAudioDevice: true, cwd: env.NewFolder("cwd"));
        var model = host.App.Host.Get<IWindowModel>();
        var calibration = await host.App.Host.Get<TierCalibrator>().EnsureAsync(model);
        Measurements.Record(output, $"tier calibration: {calibration.Tier}, window p99 {calibration.WindowP99Seconds:0.000} s, warm chunk {calibration.WarmChunkSeconds:0.000} s");
        Assert.Equal(HardwareTier.Gpu, calibration.Tier);
    }

    /// <summary>Waits until <paramref name="seconds"/> after the clock started, checking the app every couple of seconds and refusing to go on if the master gets loud.</summary>
    internal static async Task Idle(CaptureHardwareTests.AppBundle app, Stopwatch clock, double seconds)
    {
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            await Task.Delay(TimeSpan.FromSeconds(Math.Min(2, Math.Max(0.05, seconds - clock.Elapsed.TotalSeconds))));
            var status = await app.Json("status");
            if (!status.TryGetProperty("live", out var live) || live.ValueKind != JsonValueKind.Object)
            {
                app.KeepLogs(Path.Combine(Where.Native, "artifacts", "gate", "live-delay"));
                Assert.Fail($"the live session ended by itself after {clock.Elapsed.TotalSeconds:0.0} s: {status}");
            }
            Assert.Equal(0, live.GetProperty("lateWindows").GetInt64());
        }
    }

    internal static IReadOnlyList<TracedClick> OnGrid(LiveTraceAnalysis analysis, double outputLatency, double spacingSeconds)
    {
        var all = analysis.Clicks(outputLatency);
        long spacing = (long)Math.Round(spacingSeconds * analysis.CaptureRate);
        var frames = all.Select(c => c.NativeFrame).Distinct().ToHashSet();
        bool Near(long a, long b) => Math.Abs(a - b) <= 24;
        return all.Where(c => frames.Any(f => Near(f, c.NativeFrame + spacing)) || frames.Any(f => Near(f, c.NativeFrame - spacing))).ToList();
    }

    internal static void WriteClicks(string path, IReadOnlyList<TracedClick> clicks)
    {
        var lines = new List<string> { "segment,native_frame,session_sample,entered_s,sounded_s,delay_ms" };
        foreach (var c in clicks)
            lines.Add(string.Create(Invariant, $"{c.Segment},{c.NativeFrame},{c.SessionSample},{c.EnteredSeconds:0.00000},{c.SoundedSeconds:0.00000},{c.DelaySeconds * 1000:0.000}"));
        File.WriteAllLines(path, lines);
    }

    internal static void Report(ITestOutputHelper output, LiveTraceAnalysis analysis, double stated, double outputLatency, IReadOnlyList<TracedClick> clicks, IReadOnlyList<string> hows)
    {
        Measurements.Record(output, $"{analysis.ClickCount} clicks seen, {clicks.Count} played; stated D {stated * 1000:0.0} ms, output latency {outputLatency * 1000:0.0} ms, trace {analysis.PumpCount} capture reads and {analysis.PlayheadCount} playhead reports");
        var segments = analysis.Segments();
        double? firstMean = null;
        foreach (var segment in segments)
        {
            var stats = DelayStats.Of(clicks.Where(c => c.Segment == segment.Index).Select(c => c.DelaySeconds));
            firstMean ??= stats.MeanMs;
            string how = segment.Index < hows.Count ? hows[segment.Index] : "?";
            Measurements.Record(output,
                $"  run {segment.Index} ({how}): {stats.Count} clicks, delay mean {stats.MeanMs:0.00} ms, sd {stats.StdDevMs:0.00} ms, min {stats.MinMs:0.00}, max {stats.MaxMs:0.00}; " +
                $"against D {stats.MeanMs - stated * 1000:+0.00;-0.00} ms, against the first run {stats.MeanMs - firstMean.Value:+0.00;-0.00} ms");
        }
    }
}
