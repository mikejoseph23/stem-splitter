using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Hardware;

/// <summary>What to run and how much.</summary>
public sealed record BenchmarkOptions
{
    /// <summary>Length of the synthetic clip for the realtime factor when no clip is given.</summary>
    public double SyntheticClipSeconds { get; init; } = 60;

    /// <summary>How many warm 10 s chunks to time (the median is reported).</summary>
    public int WarmRuns { get; init; } = 3;

    /// <summary>Chunk length used for the whole-clip pass, in seconds. 10, as the player uses.</summary>
    public double ChunkSeconds { get; init; } = TierClassifier.ChunkSeconds;
}

/// <summary>The result of <see cref="BenchmarkRunner"/>; <see cref="ToJson"/> is what <c>stem-splitter bench</c> writes.</summary>
public sealed record BenchmarkReport(
    int Format,
    DateTimeOffset MeasuredAt,
    MachineInfo Machine,
    string Engine,
    string Model,
    double LoadSeconds,
    double ChunkSeconds,
    double ColdChunkSeconds,
    double WarmChunkSeconds,
    IReadOnlyList<double> WarmChunkRuns,
    string ClipSource,
    double ClipSeconds,
    double ClipProcessSeconds,
    double RealtimeFactor,
    long PeakMemoryBytes,
    double WindowP50Seconds,
    double WindowP99Seconds,
    int WindowCount,
    HardwareTier Tier)
{
    /// <summary>Indented JSON, camelCase.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, HardwareJson.Options) + "\n";
}

/// <summary>
/// Measures an engine on this machine: load time, a cold and a warm 10 s chunk, the realtime factor over a whole clip
/// (synthetic, or one the caller decoded), the peak working set of this process, and the p50 and p99 of one window.
/// "Cold" is the first chunk after the model has loaded; an engine that warms up while loading (the Python sidecar
/// does one pass at start) shows little difference. Peak memory is this process only: a sidecar's own memory is not
/// included.
/// </summary>
public sealed class BenchmarkRunner
{
    private readonly WindowModelRegistry _registry;
    private readonly IMachineInfoProvider _machine;
    private readonly IClock _clock;
    private readonly Func<long> _peakMemory;
    private readonly ILogger _logger;

    /// <summary>Builds the runner. <paramref name="peakMemory"/> defaults to this process's peak working set.</summary>
    public BenchmarkRunner(WindowModelRegistry registry, IMachineInfoProvider machine, IClock clock,
        Func<long>? peakMemory = null, ILogger<BenchmarkRunner>? logger = null)
    {
        _registry = registry;
        _machine = machine;
        _clock = clock;
        _peakMemory = peakMemory ?? ProcessPeakMemory;
        _logger = logger ?? NullLogger<BenchmarkRunner>.Instance;
    }

    /// <summary>
    /// Loads the model through the registry (timing the load), benchmarks it and disposes it. Throws
    /// <see cref="EngineException"/> with the reason when the model cannot run.
    /// </summary>
    public async Task<BenchmarkReport> RunAsync(string modelId, BenchmarkOptions? options = null, AudioBuffer? clip = null,
        string? clipSource = null, CancellationToken ct = default)
    {
        var t0 = _clock.UtcNow;
        using var model = await _registry.CreateAsync(modelId, ct).ConfigureAwait(false);
        double load = (_clock.UtcNow - t0).TotalSeconds;
        return await RunAsync(model, load, options, clip, clipSource, ct).ConfigureAwait(false);
    }

    /// <summary>Benchmarks a model that is already loaded; <paramref name="loadSeconds"/> is what loading it took.</summary>
    public async Task<BenchmarkReport> RunAsync(IWindowModel model, double loadSeconds, BenchmarkOptions? options = null,
        AudioBuffer? clip = null, string? clipSource = null, CancellationToken ct = default)
    {
        options ??= new BenchmarkOptions();
        var machine = await _machine.GetAsync(ct).ConfigureAwait(false);
        return await Task.Run(() => Run(model, loadSeconds, machine, options, clip, clipSource, ct), ct).ConfigureAwait(false);
    }

    private BenchmarkReport Run(IWindowModel model, double loadSeconds, MachineInfo machine, BenchmarkOptions options,
        AudioBuffer? clip, string? clipSource, CancellationToken ct)
    {
        var d = model.Descriptor;
        var timed = new TimedWindowModel(model, _clock);
        var separator = new GridSeparator(timed);
        int chunkSamples = (int)Math.Round(options.ChunkSeconds * d.SampleRate);

        // Cold, then warm, on one 10 s chunk of noise.
        var probe = BenchmarkChunks.Prepare(separator, d, options.ChunkSeconds);
        double cold = BenchmarkChunks.TimeChunk(_clock, probe, separator);
        ct.ThrowIfCancellationRequested();
        var warmRuns = new List<double>();
        for (int i = 0; i < Math.Max(1, options.WarmRuns); i++)
        {
            warmRuns.Add(BenchmarkChunks.TimeChunk(_clock, probe, separator));
            ct.ThrowIfCancellationRequested();
        }
        double warm = Median(warmRuns);

        // The whole clip, chunk by chunk, the way the job manager runs it. Window timings come from here.
        AudioBuffer audio = clip ?? BenchmarkChunks.SyntheticClip(options.SyntheticClipSeconds, d.SampleRate, d.Channels);
        string source = clipSource ?? (clip is null ? "synthetic" : "supplied");
        var run = BenchmarkChunks.Prepare(separator, audio, chunkSamples);
        timed.ResetTimings();
        var start = _clock.UtcNow;
        for (int index = 0; index < run.Plan.NumChunks; index++)
        {
            ct.ThrowIfCancellationRequested();
            BenchmarkChunks.TimeChunk(_clock, run, separator, index);
        }
        double elapsed = (_clock.UtcNow - start).TotalSeconds;
        double clipSeconds = audio.Length / (double)d.SampleRate;
        double factor = elapsed <= 0 ? 0 : clipSeconds / elapsed;

        var sorted = timed.Timings.OrderBy(x => x).ToArray();
        var tier = TierClassifier.Classify(new TierMeasurement(options.ChunkSeconds, cold, warm));
        var report = new BenchmarkReport(
            Format: 1,
            MeasuredAt: _clock.UtcNow,
            Machine: machine,
            Engine: d.EngineKind,
            Model: d.Id,
            LoadSeconds: loadSeconds,
            ChunkSeconds: options.ChunkSeconds,
            ColdChunkSeconds: cold,
            WarmChunkSeconds: warm,
            WarmChunkRuns: warmRuns,
            ClipSource: source,
            ClipSeconds: clipSeconds,
            ClipProcessSeconds: elapsed,
            RealtimeFactor: factor,
            PeakMemoryBytes: _peakMemory(),
            WindowP50Seconds: Percentile(sorted, 0.50),
            WindowP99Seconds: Percentile(sorted, 0.99),
            WindowCount: sorted.Length,
            Tier: tier);
        _logger.LogInformation("Benchmark: {Engine}/{Model} {Factor:0.0}x realtime over {Clip:0.#}s, warm chunk {Warm:0.00}s.", d.EngineKind, d.Id, factor, clipSeconds, warm);
        return report;
    }

    /// <summary>
    /// This process's peak working set. macOS does not report a peak to .NET (it reads 0), so the current working set
    /// stands in there; the benchmark samples it after the run, when the clip and stems are still alive.
    /// </summary>
    private static long ProcessPeakMemory()
    {
        using var process = Process.GetCurrentProcess();
        long peak = process.PeakWorkingSet64;
        return peak > 0 ? peak : process.WorkingSet64;
    }

    /// <summary>Nearest-rank percentile of an ascending array; 0 for an empty one.</summary>
    public static double Percentile(double[] ascending, double p)
    {
        if (ascending.Length == 0) return 0;
        int rank = (int)Math.Ceiling(p * ascending.Length);
        return ascending[Math.Clamp(rank - 1, 0, ascending.Length - 1)];
    }

    private static double Median(List<double> values)
    {
        var s = values.OrderBy(x => x).ToArray();
        return s.Length % 2 == 1 ? s[s.Length / 2] : (s[s.Length / 2 - 1] + s[s.Length / 2]) / 2;
    }
}
