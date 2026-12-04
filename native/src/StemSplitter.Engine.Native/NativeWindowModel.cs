using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Dsp;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Localization;

namespace StemSplitter.Engine.Native;

/// <summary>How the Core ML engine runs.</summary>
public sealed record NativeWindowModelOptions
{
    /// <summary>Processors Core ML may use. <see cref="CoreMLComputeUnits.CpuAndGpu"/> is the engine spike's best configuration.</summary>
    public CoreMLComputeUnits ComputeUnits { get; init; } = CoreMLComputeUnits.CpuAndGpu;

    /// <summary>Run one window while loading, so the first real window is not the slow one (about 0.25 s saved).</summary>
    public bool WarmUp { get; init; } = true;

    /// <summary>Which code runs the spectrogram and its inverse. Both match HTDemucs; Accelerate is faster.</summary>
    public SpectralBackend Spectral { get; init; } = SpectralBackend.Accelerate;
}

/// <summary>Where the time of the windows run so far went.</summary>
/// <param name="Windows">Windows run (the warm-up is not counted).</param>
/// <param name="SpecSeconds">Spectrogram (<c>_spec</c>) on the CPU.</param>
/// <param name="NetworkSeconds">The network on Core ML, including copying its outputs out.</param>
/// <param name="ISpecSeconds">Inverse spectrogram (<c>_ispec</c>) and adding the time branch, on the CPU.</param>
public readonly record struct NativeWindowTimings(int Windows, double SpecSeconds, double NetworkSeconds, double ISpecSeconds)
{
    /// <summary>All of it.</summary>
    public double TotalSeconds => SpecSeconds + NetworkSeconds + ISpecSeconds;

    /// <summary>The share of window time spent in the spectral code (both directions), 0 to 1.</summary>
    public double SpectralShare => TotalSeconds <= 0 ? 0 : (SpecSeconds + ISpecSeconds) / TotalSeconds;
}

/// <summary>
/// The native engine (engine kind <c>coreml</c>): the htdemucs network as a float32 Core ML ML Program on the GPU,
/// called through <c>libstemmodel</c>, with the spectrogram and its inverse around it on the CPU: Accelerate in the same
/// library by default, or the portable managed <see cref="DemucsSpectral"/> (<see cref="NativeWindowModelOptions.Spectral"/>).
/// Route 3 of the engine spike; see <c>docs/native-engine-spike.md</c>.
/// </summary>
/// <remarks>
/// Stems are <c>iSTFT(spec_out) + wave_out</c>. Buffers are allocated once and reused; one window at a time (calls
/// from several threads queue on a lock). The same input gives bit-identical output, also while other GPU work runs:
/// the slow lane checks that, because ONNX Runtime's Core ML provider failed exactly there.
/// </remarks>
public sealed class NativeWindowModel : IWindowModel, IDescribesCompute
{
    /// <summary>The engine kind id, as written in the model manifest.</summary>
    public const string EngineKind = "coreml";

    private readonly CoreMLModelHandle _handle;
    private readonly ISpectralPath _spectral;
    private readonly ILogger _logger;
    private readonly object _gate = new();
    private readonly float[] _mix;
    private readonly float[] _spec;
    private readonly float[] _specOut;
    private readonly float[] _waveOut;
    private NativeWindowTimings _timings;
    private bool _disposed;

    private NativeWindowModel(CoreMLModelHandle handle, ISpectralPath spectral, ModelDescriptor descriptor, SpectralBackend backend, ILogger logger,
        CoreMLComputeUnits units)
    {
        ComputeUnits = units switch
        {
            CoreMLComputeUnits.CpuOnly => "cpuOnly",
            CoreMLComputeUnits.CpuAndGpu => "cpuAndGPU",
            _ => units.ToString(),
        };
        _handle = handle;
        _spectral = spectral;
        Descriptor = descriptor;
        Spectral = backend;
        _logger = logger;
        int s = descriptor.Sources.Count, seg = descriptor.SegmentSamples;
        _mix = new float[2 * seg];
        _spec = new float[spectral.SpecLength];
        _specOut = new float[s * spectral.SpecLength];
        _waveOut = new float[s * 2 * seg];
    }

    /// <summary>Which code runs the spectral steps.</summary>
    public SpectralBackend Spectral { get; }

    /// <summary>The Core ML compute units the model was loaded with, as Core ML names them (<c>cpuAndGPU</c>).</summary>
    public string ComputeUnits { get; }

    /// <inheritdoc />
    public ModelDescriptor Descriptor { get; }

    /// <summary>Seconds the first-ever compile took on this load, or 0 when a compiled model was already cached.</summary>
    public double CompileSeconds { get; private set; }

    /// <summary>Seconds Core ML took to load the compiled model.</summary>
    public double LoadSeconds { get; private set; }

    /// <summary>Seconds the warm-up window took (0 when switched off).</summary>
    public double WarmUpSeconds { get; private set; }

    /// <summary>Where the time went since load or the last <see cref="ResetTimings"/>.</summary>
    public NativeWindowTimings Timings { get { lock (_gate) return _timings; } }

    /// <summary>Starts the timings again.</summary>
    public void ResetTimings() { lock (_gate) _timings = default; }

    /// <summary>
    /// Compiles the package into the cache if needed, loads it, checks its tensor shapes and runs one warm-up window.
    /// Throws <see cref="EngineException"/> with one readable sentence.
    /// </summary>
    /// <param name="descriptor">The model; <see cref="ModelDescriptor.EngineKind"/> should be <see cref="EngineKind"/>.</param>
    /// <param name="cache">The installed package and its compile cache.</param>
    /// <param name="options">Compute units and warm-up.</param>
    /// <param name="progress">Told about the compile (first run only), the load, the warm-up and readiness.</param>
    /// <param name="logger">Optional.</param>
    public static NativeWindowModel Load(ModelDescriptor descriptor, CoreMLCompileCache cache, NativeWindowModelOptions? options = null,
        IProgress<EngineLoadProgress>? progress = null, ILogger<NativeWindowModel>? logger = null)
    {
        options ??= new NativeWindowModelOptions();
        var log = (ILogger?)logger ?? NullLogger.Instance;
        void Report(EngineLoadStage stage, string message) => progress?.Report(new EngineLoadProgress(descriptor.Id, descriptor.EngineKind, stage, message));

        if (descriptor.Channels != 2) throw new EngineException($"The Core ML engine runs stereo models only; {descriptor.Id} has {descriptor.Channels} channels.");
        if (!Directory.Exists(cache.PackagePath)) throw new EngineException(CoreText.Format("Engine.CoreML.NotInstalled", cache.PackageName, cache.ModelDirectory));
        string? probe = CoreMLInterop.Probe();
        if (probe is not null) throw new EngineException(probe);

        ISpectralPath spectral;
        try { spectral = SpectralPath.Create(options.Spectral, descriptor.SegmentSamples); }
        catch (CoreMLException ex) { throw new EngineException(CoreText.Format("Engine.CoreML.StartFailed", descriptor.Id, ex.Message), ex); }
        double compile = 0;
        var watch = Stopwatch.StartNew();
        CoreMLModelHandle handle;
        try
        {
            cache.RemoveStale();
            handle = CompileAndLoad(descriptor, cache, options, spectral, Report, log, ref compile);
        }
        catch (Exception ex)
        {
            spectral.Dispose();
            if (ex is CoreMLException) throw new EngineException(CoreText.Format("Engine.CoreML.StartFailed", descriptor.Id, ex.Message), ex);
            if (ex is IOException or UnauthorizedAccessException) throw new EngineException(CoreText.Format("Engine.CoreML.CacheFailed", cache.Root, ex.Message), ex);
            throw;
        }
        double loaded = watch.Elapsed.TotalSeconds - compile;

        var model = new NativeWindowModel(handle, spectral, descriptor, options.Spectral, log, options.ComputeUnits) { CompileSeconds = compile, LoadSeconds = loaded };
        if (options.WarmUp)
        {
            Report(EngineLoadStage.WarmingUp, CoreText.Get("Engine.Load.WarmingUp"));
            try { model.WarmUp(); }
            catch { model.Dispose(); throw; }
        }
        progress?.Report(new EngineLoadProgress(descriptor.Id, descriptor.EngineKind, EngineLoadStage.Ready, CoreText.Get("Engine.Load.Ready"))
        {
            Compute = EngineCompute.Of(model),
        });
        log.LogInformation("Core ML engine for {Model} ready: compile {Compile:0.00}s, load {Load:0.00}s, warm-up {Warm:0.00}s, units {Units}, spectral {Spectral}.",
            descriptor.Id, compile, loaded, model.WarmUpSeconds, options.ComputeUnits, options.Spectral);
        return model;
    }

    private static CoreMLModelHandle CompileAndLoad(ModelDescriptor d, CoreMLCompileCache cache, NativeWindowModelOptions options,
        ISpectralPath spectral, Action<EngineLoadStage, string> report, ILogger log, ref double compileSeconds)
    {
        for (int attempt = 0; ; attempt++)
        {
            if (!cache.IsCompiled)
            {
                report(EngineLoadStage.Compiling, CoreText.Get("Engine.Load.CompilingMac"));
                var w = Stopwatch.StartNew();
                cache.EnsureCompiled(CoreMLInterop.Compile);
                compileSeconds += w.Elapsed.TotalSeconds;
                log.LogInformation("Compiled {Package} into {Compiled} in {Seconds:0.00}s.", cache.PackageName, cache.CompiledPath, w.Elapsed.TotalSeconds);
            }
            report(EngineLoadStage.Loading, CoreText.Get("Engine.Load.Loading"));
            try
            {
                return CoreMLInterop.Load(cache.CompiledPath, options.ComputeUnits, d.Sources.Count, d.SegmentSamples, spectral.Bins, spectral.Frames);
            }
            catch (CoreMLException ex) when (attempt == 0)
            {
                // A damaged compile (an interrupted copy, a different OS version's compiler) is recompiled once. A
                // second failure is the model itself and is reported.
                log.LogWarning("Loading the compiled model failed ({Message}); compiling it again.", ex.Message);
                cache.Invalidate();
            }
        }
    }

    private void WarmUp()
    {
        int seg = Descriptor.SegmentSamples;
        var mix = new float[2 * seg];
        for (int i = 0; i < seg; i++)
        {
            mix[i] = 0.3f * MathF.Sin(i * 0.013f);
            mix[seg + i] = 0.3f * MathF.Sin(i * 0.017f);
        }
        var stems = new float[Descriptor.Sources.Count * 2 * seg];
        var w = Stopwatch.StartNew();
        Infer(mix, stems);
        WarmUpSeconds = w.Elapsed.TotalSeconds;
        ResetTimings();
    }

    /// <inheritdoc />
    public void Infer(ReadOnlySpan<float> mix, Span<float> stems)
    {
        int per = 2 * Descriptor.SegmentSamples;
        if (mix.Length != per) throw new ArgumentException($"Expected {per} mix samples, got {mix.Length}.", nameof(mix));
        if (stems.Length != _waveOut.Length) throw new ArgumentException($"Expected {_waveOut.Length} stem samples, got {stems.Length}.", nameof(stems));

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            long t0 = Stopwatch.GetTimestamp();
            mix.CopyTo(_mix);
            _spectral.Spec(_mix, _spec);
            long t1 = Stopwatch.GetTimestamp();
            try { CoreMLInterop.Predict(_handle, _mix, _spec, _specOut, _waveOut); }
            catch (CoreMLException ex) { throw new EngineException(CoreText.Format("Engine.CoreML.WindowFailed", ex.Message), ex); }
            long t2 = Stopwatch.GetTimestamp();
            _spectral.ISpecAdd(_specOut, Descriptor.Sources.Count, _waveOut, stems);
            long t3 = Stopwatch.GetTimestamp();
            _timings = new NativeWindowTimings(
                _timings.Windows + 1,
                _timings.SpecSeconds + Stopwatch.GetElapsedTime(t0, t1).TotalSeconds,
                _timings.NetworkSeconds + Stopwatch.GetElapsedTime(t1, t2).TotalSeconds,
                _timings.ISpecSeconds + Stopwatch.GetElapsedTime(t2, t3).TotalSeconds);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _handle.Dispose();
            _spectral.Dispose();
        }
        _logger.LogDebug("Core ML engine for {Model} released.", Descriptor.Id);
    }
}
