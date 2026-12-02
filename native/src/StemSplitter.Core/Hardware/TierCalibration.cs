using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Settings;

namespace StemSplitter.Core.Hardware;

/// <summary>A measured (or forced) tier together with what it was measured for.</summary>
/// <param name="Tier">The result.</param>
/// <param name="Engine">Engine kind it was measured with.</param>
/// <param name="Model">Model id it was measured with.</param>
/// <param name="Machine">The machine it was measured on.</param>
/// <param name="MeasuredAt">UTC.</param>
/// <param name="ColdChunkSeconds">First 10 s chunk.</param>
/// <param name="WarmChunkSeconds">Second 10 s chunk.</param>
/// <param name="RealtimeFactor">Warm realtime factor.</param>
/// <param name="Windows">Model windows run during the calibration.</param>
/// <param name="Source"><c>measured</c> or <c>override</c> (the <c>STEM_TIER</c> variable).</param>
/// <param name="WindowP99Seconds">
/// The 99th percentile (nearest rank) of the time one model window took across the warm chunks of the calibration; 0
/// when it was not measured (a calibration saved before this field existed, a forced tier, or an engine too slow to run
/// a warm chunk). The live delay's compute budget is built on it.
/// </param>
public sealed record TierCalibration(
    HardwareTier Tier,
    string Engine,
    string Model,
    MachineInfo Machine,
    DateTimeOffset MeasuredAt,
    double ColdChunkSeconds,
    double WarmChunkSeconds,
    double RealtimeFactor,
    int Windows,
    string Source = TierCalibration.MeasuredSource,
    double WindowP99Seconds = 0)
{
    /// <summary>Value of <see cref="Source"/> for a real measurement.</summary>
    public const string MeasuredSource = "measured";

    /// <summary>Value of <see cref="Source"/> when <c>STEM_TIER</c> forced the answer.</summary>
    public const string OverrideSource = "override";

    /// <summary>Whether this calibration still describes the given engine, model and machine.</summary>
    public bool Matches(string engine, string model, MachineInfo machine) =>
        string.Equals(Engine, engine, StringComparison.Ordinal)
        && string.Equals(Model, model, StringComparison.Ordinal)
        && string.Equals(Machine.Fingerprint, machine.Fingerprint, StringComparison.Ordinal);
}

/// <summary>
/// Keeps the calibration in <c>settings.json</c> under the top-level key <c>tierCalibration</c>, through the
/// <see cref="SettingsStore"/>, leaving every other key alone. A write is saved at once.
/// </summary>
public sealed class TierCalibrationStore
{
    /// <summary>The settings key.</summary>
    public const string Key = "tierCalibration";

    private readonly SettingsStore _settings;

    /// <summary>Builds the store.</summary>
    public TierCalibrationStore(SettingsStore settings) => _settings = settings;

    /// <summary>The saved calibration, or null when there is none or it cannot be read.</summary>
    public TierCalibration? Read()
    {
        var node = _settings.GetNode(Key);
        if (node is null) return null;
        try { return node.Deserialize<TierCalibration>(HardwareJson.Options); }
        catch (JsonException) { return null; }
    }

    /// <summary>Saves the calibration. Throws <see cref="SettingsFileException"/> if the file cannot be written.</summary>
    public void Write(TierCalibration calibration) => _settings.WriteNow(Key, JsonSerializer.SerializeToNode(calibration, HardwareJson.Options));
}

/// <summary>Tuning for <see cref="TierCalibrator"/>.</summary>
public sealed record TierCalibratorOptions
{
    /// <summary>If the first 10 s chunk takes longer than this, the warm chunk is skipped (the answer is CPU either way).</summary>
    public TimeSpan GiveUpAfterColdChunk { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Warm chunks timed after the first one, so the window p99 rests on more than two windows (each chunk is two
    /// windows). They only run on a machine fast enough that they cost about a second in all.
    /// </summary>
    public int ExtraWarmChunks { get; init; } = 3;

    /// <summary>The extra warm chunks are skipped when the first warm chunk took longer than this.</summary>
    public double ExtraWarmMaxChunkSeconds { get; init; } = 1.5;
}

/// <summary>
/// Decides the hardware tier by running a few windows of noise through the installed engine: one cold 10 s chunk, then
/// one warm (two windows each, about 10 seconds on a machine that is only just too slow). The answer is saved with the
/// engine, model and machine it was measured for and measured again when any of them changes. The environment
/// variable <c>STEM_TIER=gpu|cpu</c> forces the answer for testing; there is no setting for it.
/// </summary>
public sealed class TierCalibrator
{
    /// <summary>The testing override.</summary>
    public const string OverrideVariable = "STEM_TIER";

    private readonly TierCalibrationStore _store;
    private readonly IMachineInfoProvider _machine;
    private readonly IClock _clock;
    private readonly Func<string, string?> _getEnvironmentVariable;
    private readonly TierCalibratorOptions _options;
    private readonly ILogger _logger;

    /// <summary>Builds the calibrator. <paramref name="getEnvironmentVariable"/> defaults to the process environment.</summary>
    public TierCalibrator(TierCalibrationStore store, IMachineInfoProvider machine, IClock clock,
        Func<string, string?>? getEnvironmentVariable = null, TierCalibratorOptions? options = null, ILogger<TierCalibrator>? logger = null)
    {
        _store = store;
        _machine = machine;
        _clock = clock;
        _getEnvironmentVariable = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        _options = options ?? new TierCalibratorOptions();
        _logger = logger ?? NullLogger<TierCalibrator>.Instance;
    }

    /// <summary>
    /// The saved calibration if it still matches this engine, model and machine; otherwise a fresh measurement,
    /// which is saved. The override variable wins over both and is never saved. The model runs on the caller's
    /// engine instance, so no second copy of the model is loaded.
    /// </summary>
    public async Task<TierCalibration> EnsureAsync(IWindowModel model, CancellationToken ct = default)
    {
        var machine = await _machine.GetAsync(ct).ConfigureAwait(false);
        var d = model.Descriptor;

        if (ReadOverride() is HardwareTier forced)
        {
            return new TierCalibration(forced, d.EngineKind, d.Id, machine, _clock.UtcNow, 0, 0, 0, 0, TierCalibration.OverrideSource);
        }

        var saved = _store.Read();
        // A GPU-tier calibration saved before the window p99 was recorded is measured once more, so the live delay
        // rests on a measured p99 and not on a mean. (Calibration is only repeated for a fast machine: about a second.)
        bool lacksP99 = saved is { Tier: HardwareTier.Gpu, WindowP99Seconds: <= 0 };
        if (saved is { Source: TierCalibration.MeasuredSource } && !lacksP99 && saved.Matches(d.EngineKind, d.Id, machine))
            return saved;

        var fresh = await Task.Run(() => Measure(model, machine), ct).ConfigureAwait(false);
        try { _store.Write(fresh); }
        catch (SettingsFileException ex) { _logger.LogWarning(ex, "The tier calibration could not be saved; it will be measured again next time."); }
        return fresh;
    }

    /// <summary>The saved policy for this engine, model and machine, or <see cref="TierPolicy.Unmeasured"/> when there is none. Never measures.</summary>
    public async Task<TierPolicy> CurrentPolicyAsync(ModelDescriptor descriptor, CancellationToken ct = default)
    {
        var machine = await _machine.GetAsync(ct).ConfigureAwait(false);
        if (ReadOverride() is HardwareTier forced)
            return TierPolicy.From(new TierCalibration(forced, descriptor.EngineKind, descriptor.Id, machine, _clock.UtcNow, 0, 0, 0, 0, TierCalibration.OverrideSource));
        var saved = _store.Read();
        return saved is { Source: TierCalibration.MeasuredSource } && saved.Matches(descriptor.EngineKind, descriptor.Id, machine)
            ? TierPolicy.From(saved)
            : TierPolicy.Unmeasured;
    }

    private HardwareTier? ReadOverride()
    {
        string? raw = _getEnvironmentVariable(OverrideVariable);
        if (string.IsNullOrWhiteSpace(raw)) return null;
        switch (raw.Trim().ToLowerInvariant())
        {
            case "gpu": return HardwareTier.Gpu;
            case "cpu": return HardwareTier.Cpu;
            default:
                _logger.LogWarning("{Variable}={Value} is not gpu or cpu; measuring instead.", OverrideVariable, raw);
                return null;
        }
    }

    private TierCalibration Measure(IWindowModel model, MachineInfo machine)
    {
        var timed = new TimedWindowModel(model, _clock);
        var separator = new GridSeparator(timed);
        var run = BenchmarkChunks.Prepare(separator, model.Descriptor, TierClassifier.ChunkSeconds);

        double cold = BenchmarkChunks.TimeChunk(_clock, run, separator);
        int windowsAtCold = timed.Timings.Count;
        double warm = cold;
        bool warmRan = false;
        if (cold <= _options.GiveUpAfterColdChunk.TotalSeconds)
        {
            warm = BenchmarkChunks.TimeChunk(_clock, run, separator);
            warmRan = true;
        }

        // Window times of the warm chunks only: the cold chunk carries the engine's first-run costs, which a session
        // started later does not pay again. The first warm chunk's two windows are the minimum; a quick machine times a few more.
        int coldWindows = windowsAtCold;
        if (warmRan && warm <= _options.ExtraWarmMaxChunkSeconds)
            for (int i = 0; i < _options.ExtraWarmChunks; i++) BenchmarkChunks.TimeChunk(_clock, run, separator);
        var warmWindows = timed.Timings.Skip(coldWindows).OrderBy(x => x).ToArray();
        double p99 = BenchmarkRunner.Percentile(warmWindows, 0.99);

        var m = new TierMeasurement(TierClassifier.ChunkSeconds, cold, warm);
        var tier = TierClassifier.Classify(m);
        _logger.LogInformation("Tier calibration: {Tier} ({Factor:0.0}x realtime, warm chunk {Warm:0.00}s, window p99 {P99:0.000}s over {Windows} warm windows).",
            tier, m.RealtimeFactor, warm, p99, warmWindows.Length);
        return new TierCalibration(tier, model.Descriptor.EngineKind, model.Descriptor.Id, machine, _clock.UtcNow,
            cold, warm, m.RealtimeFactor, timed.Timings.Count, WindowP99Seconds: p99);
    }
}
