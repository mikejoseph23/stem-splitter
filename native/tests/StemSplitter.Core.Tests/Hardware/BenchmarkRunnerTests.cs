#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text.Json;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Tests.Models;

namespace StemSplitter.Core.Tests.Hardware;

public class BenchmarkRunnerTests : IDisposable
{
    private readonly ModelTestPaths _paths = new();
    private readonly ManualClock _clock = new();
    private readonly ModelStore _store;

    public BenchmarkRunnerTests()
    {
        // A python htdemucs entry: the first-run default builds a coreml model (D7), which this test does not register.
        ModelTestData.WriteManifest(_paths, """
            {"format":1,"models":[{"id":"htdemucs","engine":"python","sources":["drums","bass","other","vocals"],
              "samplerate":44100,"channels":2,"segment_samples":343980,"license_note":"test"}]}
            """);
        _store = new ModelStore(_paths);
    }

    public void Dispose()
    {
        _store.Dispose();
        _paths.Dispose();
    }

    private sealed class SlowFactory(ManualClock clock, TimeSpan load, TimeSpan perWindow) : IWindowModelFactory
    {
        public string Kind => "python";
        public Task<Capability> CheckAsync(ModelEntry entry, string modelDirectory, CancellationToken ct) => Task.FromResult(Capability.Yes);
        public IWindowModel Create(ModelEntry entry, string modelDirectory)
        {
            clock.Advance(load);
            return new SlowFakeModel(clock, perWindow);
        }
    }

    private BenchmarkRunner Runner(TimeSpan load, TimeSpan perWindow, long memory = 123_456_789) =>
        new(new WindowModelRegistry(_store, new IWindowModelFactory[] { new SlowFactory(_clock, load, perWindow) }),
            new FixedMachine(TestMachine.Studio), _clock, () => memory);

    [Fact]
    public async Task The_report_carries_the_live_delay_its_p99_gives_and_progress_runs_to_the_end()
    {
        var runner = Runner(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(0.5));
        var fractions = new List<double>();

        var r = await runner.RunAsync("htdemucs", new BenchmarkOptions { SyntheticClipSeconds = 30 }, progress: new Collect(fractions));

        Assert.Equal(343980 / 44100.0 + 2 * 0.5 + 0.5, r.LiveDelaySeconds, 6); // window + 2 x p99 + margin
        Assert.Null(r.ComputeUnits); // the fake engine does not say what it computes on
        Assert.Equal(0, fractions[0]);
        Assert.Equal(1, fractions[^1]);
        Assert.True(fractions.Zip(fractions.Skip(1)).All(p => p.Second >= p.First), "progress never goes back");
    }

    private sealed class Collect(List<double> into) : IProgress<double>
    {
        public void Report(double value) => into.Add(value);
    }

    [Fact]
    public async Task The_report_carries_load_time_chunk_times_realtime_factor_and_percentiles()
    {
        var runner = Runner(TimeSpan.FromSeconds(2.5), TimeSpan.FromSeconds(0.5));

        var r = await runner.RunAsync("htdemucs", new BenchmarkOptions { SyntheticClipSeconds = 30 });

        Assert.Equal(2.5, r.LoadSeconds, 6);
        Assert.Equal(1.0, r.ColdChunkSeconds, 6);   // a 10 s chunk is two windows
        Assert.Equal(1.0, r.WarmChunkSeconds, 6);
        Assert.Equal(3, r.WarmChunkRuns.Count);
        Assert.Equal("synthetic", r.ClipSource);
        Assert.Equal(30.0, r.ClipSeconds, 6);
        Assert.Equal(r.WindowCount * 0.5, r.ClipProcessSeconds, 6);
        Assert.Equal(r.ClipSeconds / r.ClipProcessSeconds, r.RealtimeFactor, 6);
        Assert.Equal(0.5, r.WindowP50Seconds, 6);
        Assert.Equal(0.5, r.WindowP99Seconds, 6);
        Assert.Equal(123_456_789, r.PeakMemoryBytes);
        Assert.Equal("python", r.Engine);
        Assert.Equal("htdemucs", r.Model);
        Assert.Equal(HardwareTier.Gpu, r.Tier);
        Assert.Equal(TestMachine.Studio, r.Machine);
    }

    [Fact]
    public async Task A_supplied_clip_is_used_and_labelled()
    {
        var runner = Runner(TimeSpan.Zero, TimeSpan.FromSeconds(0.25));
        var clip = new AudioBuffer(2, 44100 * 15);
        clip.Data[1000] = 0.5f;

        var r = await runner.RunAsync("htdemucs", new BenchmarkOptions(), clip, "song.m4a");

        Assert.Equal("song.m4a", r.ClipSource);
        Assert.Equal(15.0, r.ClipSeconds, 6);
    }

    [Fact]
    public async Task A_slow_engine_is_reported_as_the_cpu_tier()
    {
        var runner = Runner(TimeSpan.Zero, TimeSpan.FromSeconds(3));
        var r = await runner.RunAsync("htdemucs", new BenchmarkOptions { SyntheticClipSeconds = 10, WarmRuns = 1 });
        Assert.Equal(HardwareTier.Cpu, r.Tier);
        Assert.True(r.RealtimeFactor < TierClassifier.MinRealtimeFactor);
    }

    [Fact]
    public async Task The_json_report_names_the_machine_the_engine_and_the_numbers()
    {
        var runner = Runner(TimeSpan.Zero, TimeSpan.FromSeconds(0.5));
        var r = await runner.RunAsync("htdemucs", new BenchmarkOptions { SyntheticClipSeconds = 10, WarmRuns = 1 });

        using var doc = JsonDocument.Parse(r.ToJson());
        var root = doc.RootElement;
        Assert.Equal("python", root.GetProperty("engine").GetString());
        Assert.Equal("htdemucs", root.GetProperty("model").GetString());
        Assert.Equal("gpu", root.GetProperty("tier").GetString());
        var machine = root.GetProperty("machine");
        Assert.Equal("Apple M3 Ultra", machine.GetProperty("cpu").GetString());
        Assert.Equal(32, machine.GetProperty("logicalCores").GetInt32());
        Assert.Equal(512L << 30, machine.GetProperty("memoryBytes").GetInt64());
        Assert.Equal("macOS", machine.GetProperty("osFamily").GetString());
        Assert.True(root.GetProperty("realtimeFactor").GetDouble() > 0);
        foreach (string key in new[] { "loadSeconds", "coldChunkSeconds", "warmChunkSeconds", "peakMemoryBytes", "windowP50Seconds", "windowP99Seconds" })
            Assert.True(root.TryGetProperty(key, out _), key);
    }

    [Fact]
    public async Task A_model_that_cannot_run_gives_the_registry_reason()
    {
        var runner = new BenchmarkRunner(new WindowModelRegistry(_store, Array.Empty<IWindowModelFactory>()), new FixedMachine(TestMachine.Studio), _clock, () => 0);
        var ex = await Assert.ThrowsAsync<EngineException>(() => runner.RunAsync("htdemucs"));
        Assert.Contains("python", ex.Message);
    }

    [Theory]
    [InlineData(new double[0], 0.5, 0)]
    [InlineData(new[] { 7.0 }, 0.99, 7)]
    public void Percentile_handles_empty_and_single_inputs(double[] values, double p, double expected) =>
        Assert.Equal(expected, BenchmarkRunner.Percentile(values, p));

    [Fact]
    public void Percentile_is_nearest_rank()
    {
        double[] hundred = Enumerable.Range(1, 100).Select(i => (double)i).ToArray();
        Assert.Equal(50, BenchmarkRunner.Percentile(hundred, 0.50));
        Assert.Equal(99, BenchmarkRunner.Percentile(hundred, 0.99));
        Assert.Equal(100, BenchmarkRunner.Percentile(hundred, 1.0));
        double[] four = { 1, 2, 3, 100 };
        Assert.Equal(2, BenchmarkRunner.Percentile(four, 0.5));
        Assert.Equal(100, BenchmarkRunner.Percentile(four, 0.99));
    }
}

public class MachineInfoTests
{
    [Fact]
    public void The_fingerprint_ignores_os_version_and_small_memory_differences_but_not_hardware()
    {
        var a = TestMachine.Studio;
        Assert.Equal(a.Fingerprint, (a with { Os = "Darwin 28.0" }).Fingerprint);
        Assert.Equal(a.Fingerprint, (a with { MemoryBytes = a.MemoryBytes - (100L << 20) }).Fingerprint);
        Assert.NotEqual(a.Fingerprint, (a with { LogicalCores = 16 }).Fingerprint);
        Assert.NotEqual(a.Fingerprint, (a with { Cpu = "Apple M3 Max" }).Fingerprint);
        Assert.NotEqual(a.Fingerprint, (a with { MemoryBytes = 256L << 30 }).Fingerprint);
        Assert.NotEqual(a.Fingerprint, (a with { OsFamily = "Linux" }).Fingerprint);
    }

    private sealed class NoProcessRunner : IProcessRunner
    {
        public Task<ProcessResult> RunAsync(ProcessSpec spec, CancellationToken ct = default) => throw new System.ComponentModel.Win32Exception("no such program");
        public IRunningProcess Start(ProcessSpec spec) => throw new NotSupportedException();
    }

    [Fact]
    public async Task The_provider_always_returns_a_usable_description_even_if_the_cpu_name_cannot_be_read()
    {
        var info = await new MachineInfoProvider(new NoProcessRunner()).GetAsync();
        Assert.False(string.IsNullOrWhiteSpace(info.Cpu));
        Assert.True(info.LogicalCores > 0);
        Assert.True(info.MemoryBytes > 0);
        Assert.Contains(info.OsFamily, new[] { "macOS", "Windows", "Linux" });
    }
}
