#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Engine;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Models;
using StemSplitter.Hosting;
using StemSplitter.Tests;

namespace StemSplitter.Core.Tests.Hardware;

/// <summary>
/// Slow lane: the benchmark and the tier calibration against the real Python sidecar on this machine's GPU. The
/// numbers are for the record (they print), not a gate; the test only asserts that they are sane.
/// Uses temp library and data folders, never the real ones.
/// </summary>
[Slow]
[Collection("python-sidecar")]
public class BenchmarkSlowTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("stem-bench").FullName;

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    [Fact]
    public async Task The_benchmark_runs_against_the_python_sidecar_and_prints_a_realtime_factor()
    {
        await using var host = StemSplitterHost.Create(HostOptions.ForTests(_temp) with { UseFakes = false });

        var check = await host.Get<WindowModelRegistry>().CheckAsync(DefaultManifest.DefaultModelId);
        Assert.True(check.Supported, check.Reason);

        var report = await host.Get<BenchmarkRunner>().RunAsync(DefaultManifest.DefaultModelId, new BenchmarkOptions { SyntheticClipSeconds = 30, WarmRuns = 2 });

        string line = $"BENCHMARK realtime factor {report.RealtimeFactor:0.0}x over {report.ClipSeconds:0}s " +
                      $"(load {report.LoadSeconds:0.0}s, cold chunk {report.ColdChunkSeconds:0.00}s, warm chunk {report.WarmChunkSeconds:0.00}s, " +
                      $"window p50 {report.WindowP50Seconds:0.000}s p99 {report.WindowP99Seconds:0.000}s, tier {report.Tier}, {report.Machine.Cpu})";
        Console.WriteLine(line);
        output.WriteLine(line);
        output.WriteLine(report.ToJson());

        Assert.Equal("python", report.Engine);
        Assert.True(report.RealtimeFactor > 0.1, "implausibly slow");
        Assert.True(report.WindowCount > 0);
        Assert.True(report.WindowP99Seconds >= report.WindowP50Seconds);
    }

    [Fact]
    public async Task Tier_calibration_on_the_sidecar_is_measured_once_and_then_read_back()
    {
        await using var host = StemSplitterHost.Create(HostOptions.ForTests(_temp) with { UseFakes = false });
        var calibrator = host.Get<TierCalibrator>();
        using var model = await host.Get<WindowModelRegistry>().CreateAsync(DefaultManifest.DefaultModelId);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var first = await calibrator.EnsureAsync(model);
        double measuredIn = watch.Elapsed.TotalSeconds;
        watch.Restart();
        var second = await calibrator.EnsureAsync(model);

        string line = $"CALIBRATION {first.Tier} at {first.RealtimeFactor:0.0}x realtime (warm 10s chunk {first.WarmChunkSeconds:0.00}s), measured in {measuredIn:0.0}s";
        Console.WriteLine(line);
        output.WriteLine(line);

        Assert.Equal(first, second);
        Assert.True(watch.Elapsed.TotalSeconds < 1, "the second call should read the saved answer");
        Assert.True(File.Exists(Path.Combine(_temp, "data", "settings.json")));
    }
}
