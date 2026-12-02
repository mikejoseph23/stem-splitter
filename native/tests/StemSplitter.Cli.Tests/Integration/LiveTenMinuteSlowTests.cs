#pragma warning disable xUnit1051 // slow tests: a cancelled test run is handled by the timeouts below
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Live;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Tests;

namespace StemSplitter.Cli.Tests.Integration;

/// <summary>
/// M20 part A: ten minutes of simulated capture at real time on the real engine (Core ML when the native export is
/// installed), driven through the command line like the other slow integration tests. The audio device is the fake that
/// keeps real time, so nothing opens a device or asks for a permission. Reported, and written to the measurements file:
/// window inference p50 and p99, late windows (expect zero), queue underruns, drift corrections, and the managed heap
/// and working set over time (expect no growth once the first minute has passed).
/// </summary>
[Slow]
[Collection("m12-native")]
public class LiveTenMinuteSlowTests(IntegrationEnvironment env, ITestOutputHelper output)
{
    private const double CaptureSeconds = 600;
    private const double SampleEverySeconds = 30;
    private const double WarmUpSeconds = 90;

    [Fact(Timeout = 25 * 60 * 1000)]
    public async Task Ten_minutes_of_simulated_capture_has_no_late_windows_and_no_memory_growth()
    {
        string source = await LiveSource.PathAsync();
        await using var host = await RunningHost.StartAsync(env, fakeAudioDevice: true, cwd: env.NewFolder("cwd"));
        var model = host.App.Host.Get<IWindowModel>();
        string engine = await IntegrationEnvironment.EngineOf(host.Cli);
        var calibration = await host.App.Host.Get<TierCalibrator>().EnsureAsync(model);
        var expected = host.App.Host.Get<LiveSessionFactory>().DelayFor(model.Descriptor);
        Measurements.Record(output, $"M20 10 minute capture on the {engine} engine: D {expected.Seconds:0.000} s (window {expected.WindowSeconds:0.000} + 2 x {expected.WindowP99Seconds:0.000} + {LiveDelay.MarginSeconds:0.0}, basis {expected.Basis}); " +
            $"calibration {calibration.Tier}, warm 10 s chunk {calibration.WarmChunkSeconds:0.000} s, {calibration.RealtimeFactor:0.0}x");

        var started = (await host.Cli.Json("capture", "start", "--simulate", source)).Deserialize<CaptureStartResult>(CommandJson.Options)!;
        Assert.Equal("simulate", started.Kind);
        Assert.False(started.KeepingStems);
        Assert.Equal(expected.Seconds, started.DelaySeconds, 3);
        var session = host.App.Host.Get<CaptureController>().Session!;
        // The fake device keeps everything it plays in its record tap (the real one's is a ring) until something reads it, which
        // grows by 21 MB a minute; empty it as a recording would, or the memory numbers below measure the fake and not the product.
        var fake = host.App.Host.Get<FakeAudioEngine>();
        var drain = new float[16384];

        // Sample once the session has settled; then every 30 s until ten minutes have been captured.
        var samples = new List<Sample>();
        var process = Process.GetCurrentProcess();
        var watch = Stopwatch.StartNew();
        double next = 0;
        while (true)
        {
            while (fake.ReadRecordTap(drain) > 0) { }
            var now = host.Now;
            Assert.Equal(PlayerMode.Live, now.Mode);
            Assert.Null(now.Error);
            double captured = now.Live!.SecondsCaptured;
            if (captured >= next)
            {
                process.Refresh();
                GC.Collect(2, GCCollectionMode.Forced, blocking: true);
                var stats = session.Stats;
                var sample = new Sample(captured, watch.Elapsed.TotalSeconds, process.WorkingSet64, GC.GetTotalMemory(false),
                    stats.WindowsRun, stats.LateWindows, host.Player.Underruns, stats.DriftCorrections, stats.WorstFillErrorSeconds, now.Position);
                samples.Add(sample);
                Measurements.Record(output, $"M20 t={sample.Captured,6:0.0} s captured, wall {sample.Wall,6:0.0} s: working set {sample.WorkingSet / 1048576.0,7:0.0} MB, managed {sample.Managed / 1048576.0,6:0.0} MB, " +
                    $"windows {sample.Windows}, late {sample.Late}, underruns {sample.Underruns}, drift corrections {sample.Corrections}, worst fill error {sample.WorstFill * 1000:0.0} ms, playing at {sample.Position:0.0} s");
                next += SampleEverySeconds;
            }
            if (captured >= CaptureSeconds) break;
            Assert.True(watch.Elapsed.TotalSeconds < CaptureSeconds + 120, $"the capture is at {captured:0.0} s of {CaptureSeconds:0} after {watch.Elapsed.TotalSeconds:0} s of wall time");
            await Task.Delay(500);
        }
        double wall = watch.Elapsed.TotalSeconds;

        var final = session.Stats;
        var times = final.WindowSeconds.Order().ToArray();
        double p50 = BenchmarkRunner.Percentile(times, 0.5), p99 = BenchmarkRunner.Percentile(times, 0.99), max = times[^1];
        var stopped = (await host.Cli.Json("capture", "stop")).Deserialize<CaptureStopResult>(CommandJson.Options)!;

        // Memory: a straight line through the samples taken after the warm-up, in MB per minute.
        var settled = samples.Where(s => s.Captured >= WarmUpSeconds).ToList();
        double managedPerMinute = Slope(settled, s => s.Managed / 1048576.0) * 60;
        double workingPerMinute = Slope(settled, s => s.WorkingSet / 1048576.0) * 60;
        double managedDelta = (settled[^1].Managed - settled[0].Managed) / 1048576.0;
        double workingDelta = (settled[^1].WorkingSet - settled[0].WorkingSet) / 1048576.0;

        Measurements.Record(output, $"M20 RESULT engine {engine}, {stopped.SecondsCaptured:0.0} s captured in {wall:0.0} s of wall time: {times.Length} windows, p50 {p50:0.000} s, p99 {p99:0.000} s, max {max:0.000} s " +
            $"(calibration p99 {calibration.WindowP99Seconds:0.000} s); late windows {stopped.LateWindows}; underruns {host.Player.Underruns}; drift corrections {final.DriftCorrections}, worst queue fill error {final.WorstFillErrorSeconds * 1000:0.0} ms; D {started.DelaySeconds:0.000} s");
        Measurements.Record(output, $"M20 RESULT memory from {settled[0].Captured:0} s to {settled[^1].Captured:0} s: managed after a full GC {settled[0].Managed / 1048576.0:0.0} -> {settled[^1].Managed / 1048576.0:0.0} MB " +
            $"({managedDelta:+0.0;-0.0} MB, slope {managedPerMinute:+0.00;-0.00} MB/min); working set {settled[0].WorkingSet / 1048576.0:0.0} -> {settled[^1].WorkingSet / 1048576.0:0.0} MB ({workingDelta:+0.0;-0.0} MB, slope {workingPerMinute:+0.00;-0.00} MB/min)");

        Assert.InRange(stopped.SecondsCaptured, CaptureSeconds, CaptureSeconds + 5);
        Assert.Equal(0, stopped.LateWindows);
        Assert.Equal(0, settled[^1].Late);
        // "No growth": the managed heap, after a full collection, stays within 16 MB over the last 8.5 minutes; the working set
        // (which includes the model's own allocations and the allocator's caching) within 128 MB. Both are reported above.
        Assert.True(managedDelta < 16, $"the managed heap grew by {managedDelta:0.0} MB over {settled[^1].Captured - settled[0].Captured:0} s");
        Assert.True(workingDelta < 128, $"the working set grew by {workingDelta:0.0} MB over {settled[^1].Captured - settled[0].Captured:0} s");
    }

    private sealed record Sample(double Captured, double Wall, long WorkingSet, long Managed, long Windows, long Late, long Underruns, int Corrections, double WorstFill, double Position);

    /// <summary>Least squares slope of <paramref name="value"/> against captured seconds.</summary>
    private static double Slope(List<Sample> samples, Func<Sample, double> value)
    {
        double n = samples.Count, sx = 0, sy = 0, sxx = 0, sxy = 0;
        foreach (var s in samples)
        {
            double x = s.Captured, y = value(s);
            sx += x; sy += y; sxx += x * x; sxy += x * y;
        }
        double denominator = n * sxx - sx * sx;
        return denominator == 0 ? 0 : (n * sxy - sx * sy) / denominator;
    }
}

/// <summary>Eleven minutes of music for the 10 minute capture: the first two test tracks that are long enough, joined, as a 64 kbit/s MP3 (built once into the gitignored <c>native/artifacts/test-fixtures/m20</c>).</summary>
internal static class LiveSource
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task<string> PathAsync()
    {
        string folder = Path.Combine(Where.Native, "artifacts", "test-fixtures", "m20");
        string path = Path.Combine(folder, "live-11-minutes.mp3");
        await Gate.WaitAsync();
        try
        {
            if (File.Exists(path)) return path;
            Directory.CreateDirectory(folder);
            string list = Path.Combine(folder, "live-11-minutes.txt");
            File.WriteAllLines(list, new[] { $"file '{Where.TestTrack(1)}'", $"file '{Where.TestTrack(3)}'" });
            string partial = path + ".partial.mp3";
            var psi = new ProcessStartInfo("ffmpeg") { RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (string a in new[] { "-v", "error", "-y", "-f", "concat", "-safe", "0", "-i", list, "-t", "660", "-ac", "2", "-ar", "44100", "-c:a", "libmp3lame", "-b:a", "64k", partial })
                psi.ArgumentList.Add(a);
            using var process = Process.Start(psi)!;
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            if (process.ExitCode != 0) Assert.Fail($"ffmpeg could not build the 11 minute test file:\n{await stderr}");
            File.Move(partial, path, overwrite: true);
            return path;
        }
        finally { Gate.Release(); }
    }
}
