using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.ML.OnnxRuntime;
using StemSplitter.Core.Dsp;
using StemSplitter.Core.Engine;

namespace StemSplitter.Engine.Onnx;

/// <summary>Where the time of the windows run so far went.</summary>
/// <param name="Windows">Windows run (the load's check window is not counted).</param>
/// <param name="SpecSeconds">Spectrogram (<c>_spec</c>) on the CPU.</param>
/// <param name="NetworkSeconds">The network on ONNX Runtime.</param>
/// <param name="ISpecSeconds">Inverse spectrogram (<c>_ispec</c>) and adding the time branch, on the CPU.</param>
public readonly record struct OnnxWindowTimings(int Windows, double SpecSeconds, double NetworkSeconds, double ISpecSeconds)
{
    /// <summary>All of it.</summary>
    public double TotalSeconds => SpecSeconds + NetworkSeconds + ISpecSeconds;

    /// <summary>The share of window time spent in the spectral code (both directions), 0 to 1.</summary>
    public double SpectralShare => TotalSeconds <= 0 ? 0 : (SpecSeconds + ISpecSeconds) / TotalSeconds;
}

/// <summary>
/// The ONNX engine (engine kind <c>onnx</c>): the htdemucs network (<c>htdemucs.net.onnx</c>, network only) on ONNX
/// Runtime, DirectML on Windows with the CPU provider as the fallback, and the spectrogram and its inverse around it in
/// Core's managed <see cref="DemucsSpectral"/>. Route 2 of the engine spike; see <c>onnx-engine-spike.md</c>.
/// </summary>
/// <remarks>
/// Stems are <c>iSTFT(spec_out) + wave_out</c>. Buffers are allocated once and reused; one window at a time (calls from
/// several threads queue on a lock). Before DirectML separates anything it passes <see cref="OnnxSelfCheck"/>; when it
/// does not, the CPU provider runs and <see cref="ComputeNote"/> says why.
/// </remarks>
public sealed class OnnxWindowModel : IWindowModel, IDescribesCompute
{
    /// <summary>The engine kind id, as written in the model manifest.</summary>
    public const string EngineKind = "onnx";

    private readonly OnnxNetwork _network;
    private readonly DemucsSpectral _spectral;
    private readonly float[] _wave;
    private readonly ILogger _logger;
    private readonly object _gate = new();
    private OnnxWindowTimings _timings;
    private bool _disposed;

    private OnnxWindowModel(OnnxNetwork network, DemucsSpectral spectral, ModelDescriptor descriptor, ILogger logger)
    {
        _network = network;
        _spectral = spectral;
        Descriptor = descriptor;
        _logger = logger;
        _wave = new float[network.WaveOut.Length];
    }

    /// <inheritdoc />
    public ModelDescriptor Descriptor { get; }

    /// <summary>The provider the network runs on.</summary>
    public OnnxProvider Provider => _network.Provider;

    /// <inheritdoc />
    public string ComputeUnits => OnnxProviderNames.Name(Provider);

    /// <summary>Why the CPU runs although DirectML was wanted (the self-check failed, DirectML did not start), or null.</summary>
    public string? FallbackReason { get; private set; }

    /// <inheritdoc />
    public string? ComputeNote => FallbackReason;

    /// <summary>The graphics card's worst stem against the CPU reference in the load's self-check, or null when none ran.</summary>
    public double? SelfCheckSnrDb { get; private set; }

    /// <summary>Each stem's SNR in a passed self-check, in model order; empty when none passed on this model.</summary>
    public IReadOnlyList<double> SelfCheckStemSnrDb { get; private set; } = Array.Empty<double>();

    /// <summary>Seconds spent computing the CPU reference for the self-check (the first load on a machine only; else 0).</summary>
    public double ReferenceSeconds { get; private set; }

    /// <summary>Seconds ONNX Runtime took to open the session that runs.</summary>
    public double LoadSeconds { get; private set; }

    /// <summary>Seconds the self-check's two windows took on the graphics card (0 on the CPU, which needs no warm-up window).</summary>
    public double SelfCheckSeconds { get; private set; }

    /// <summary>Where the time went since load or the last <see cref="ResetTimings"/>.</summary>
    public OnnxWindowTimings Timings { get { lock (_gate) return _timings; } }

    /// <summary>Starts the timings again.</summary>
    public void ResetTimings() { lock (_gate) _timings = default; }

    /// <summary>The ONNX engine's load context: what to open, where its cache lives, how to report.</summary>
    internal sealed record LoadContext(
        ModelDescriptor Descriptor,
        string GraphPath,
        OnnxEngineCache Cache,
        OnnxWindowModelOptions Options,
        OnnxRuntimeInfo Runtime,
        Func<string, OnnxProvider, OnnxWindowModelOptions, InferenceSession> OpenSession,
        TimeProvider Time,
        IProgress<EngineLoadProgress>? Progress,
        ILogger Logger);

    /// <summary>
    /// Opens the model on the provider <see cref="OnnxWindowModelOptions.Provider"/> asks for. DirectML must pass the
    /// self-check first (the first load on a machine also computes the CPU reference for it); when it cannot start or
    /// fails, the CPU provider runs and <see cref="FallbackReason"/> says why. Throws <see cref="EngineException"/> with
    /// one readable sentence when nothing can run the model.
    /// </summary>
    internal static OnnxWindowModel Load(LoadContext c)
    {
        var d = c.Descriptor;
        void Report(EngineLoadStage stage, string message, EngineCompute? compute = null) =>
            c.Progress?.Report(new EngineLoadProgress(d.Id, d.EngineKind, stage, message) { Compute = compute });

        if (d.Channels != 2) throw new EngineException($"The ONNX engine runs stereo models only; {d.Id} has {d.Channels} channels.");
        if (c.Runtime.Problem is { } problem) throw new EngineException(problem);
        if (!File.Exists(c.GraphPath)) throw new EngineException($"The ONNX model {Path.GetFileName(c.GraphPath)} is not installed in {Path.GetDirectoryName(c.GraphPath)}.");

        bool wantGpu = c.Options.Provider != OnnxProviderChoice.Cpu;
        string? fallback = null;
        if (wantGpu && !c.Runtime.HasDirectML)
        {
            // Auto on a runtime without DirectML (the CPU-only build, tests on a Mac) is simply the CPU; asking for it is noted.
            if (c.Options.Provider == OnnxProviderChoice.DirectML)
                fallback = "This build of ONNX Runtime has no DirectML, so the CPU separates instead.";
            wantGpu = false;
        }

        OnnxWindowModel? model = null;
        double referenceSeconds = 0, checkSeconds = 0;
        double? worst = null;
        if (wantGpu)
        {
            Report(EngineLoadStage.Loading, "Loading the separation model.");
            var (gpu, reason, refSeconds, chkSeconds, snr) = TryGraphicsCard(c, Report);
            model = gpu;
            fallback = reason;
            referenceSeconds = refSeconds;
            checkSeconds = chkSeconds;
            worst = snr;
        }

        if (model is null)
        {
            if (!wantGpu) Report(EngineLoadStage.Loading, "Loading the separation model.");
            // No usable graphics card is the normal case on a virtual machine and many PCs: information, not a warning.
            if (fallback == OnnxText.NoUsableGraphicsCard) c.Logger.LogInformation("ONNX engine for {Model}: {Reason}", d.Id, fallback);
            else if (fallback is not null) c.Logger.LogWarning("ONNX engine for {Model}: {Reason}", d.Id, fallback);
            model = Open(c, OnnxProvider.Cpu, out double openSeconds);
            model.LoadSeconds = openSeconds;
        }
        model.FallbackReason = fallback;
        model.ReferenceSeconds = referenceSeconds;
        model.SelfCheckSeconds = checkSeconds;
        model.SelfCheckSnrDb = worst;

        try
        {
            c.Cache.WriteLastLoad(new OnnxEngineCache.LastLoad(model.ComputeUnits, fallback, c.Time.GetUtcNow(),
                worst is { } w && double.IsFinite(w) ? Math.Round(w, 1) : null, c.Runtime.Version));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            c.Logger.LogDebug("Could not note the ONNX engine's provider in {Path}: {Message}", c.Cache.LastLoadPath, ex.Message);
        }

        var compute = EngineCompute.Of(model);
        Report(EngineLoadStage.Ready, "The separation engine is ready.", compute);
        c.Logger.LogInformation("ONNX engine for {Model} ready on {Provider} (ONNX Runtime {Version}): load {Load:0.00}s, reference {Reference:0.00}s, check {Check:0.00}s{Note}.",
            d.Id, model.ComputeUnits, c.Runtime.Version, model.LoadSeconds, referenceSeconds, checkSeconds, fallback is null ? "" : "; " + fallback);
        return model;
    }

    /// <summary>DirectML with its self-check, or null and the sentence that says why not.</summary>
    private static (OnnxWindowModel? Model, string? Reason, double ReferenceSeconds, double CheckSeconds, double? WorstSnrDb) TryGraphicsCard(
        LoadContext c, Action<EngineLoadStage, string, EngineCompute?> report)
    {
        var d = c.Descriptor;
        int outLength = d.Sources.Count * 2 * d.SegmentSamples;
        var window = OnnxSelfCheck.Window(d.SegmentSamples);

        // DirectML first: a machine without a usable graphics card (DevBox1, a VM) fails here in a fraction of a second
        // and never pays for the CPU reference.
        OnnxWindowModel gpu;
        double openSeconds;
        try { gpu = Open(c, OnnxProvider.DirectML, out openSeconds); }
        catch (EngineException ex)
        {
            c.Logger.LogInformation("DirectML did not open for {Model}: {Message}", d.Id, ex.InnerException?.Message ?? ex.Message);
            return (null, OnnxText.DirectMLCouldNotStart(ex.InnerException?.Message ?? ex.Message),
                0, 0, null);
        }

        // The CPU reference: once per model and machine, kept in the model's cache folder.
        double referenceSeconds = 0;
        var reference = c.Cache.ReadReference(outLength);
        if (reference is null)
        {
            report(EngineLoadStage.Compiling, "Checking the graphics card against the CPU (first run only).", null);
            var watch = Stopwatch.StartNew();
            try
            {
                using var cpu = Open(c, OnnxProvider.Cpu, out _);
                reference = new float[outLength];
                cpu.Infer(window, reference);
            }
            catch
            {
                gpu.Dispose();
                throw;
            }
            referenceSeconds = watch.Elapsed.TotalSeconds;
            try { c.Cache.WriteReference(reference); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                c.Logger.LogWarning("Could not keep the ONNX engine's check reference in {Path} ({Message}); the next load computes it again.", c.Cache.ReferencePath, ex.Message);
            }
        }

        report(EngineLoadStage.WarmingUp, "Checking the separation engine on the graphics card.", null);
        var check = Stopwatch.StartNew();
        var first = new float[outLength];
        var second = new float[outLength];
        OnnxSelfCheck.Verdict verdict;
        try
        {
            gpu.Infer(window, first);
            gpu.Infer(window, second);
            verdict = OnnxSelfCheck.Judge(reference, first, second, d.Sources, c.Options.SelfCheckMinSnrDb);
        }
        catch (EngineException ex)
        {
            verdict = new OnnxSelfCheck.Verdict(false, double.NaN,
                $"DirectML failed on this graphics card's check window ({OnnxText.FirstLine(ex.InnerException?.Message ?? ex.Message)}), so the CPU separates instead.");
        }
        double checkSeconds = check.Elapsed.TotalSeconds;
        double? worst = double.IsNaN(verdict.WorstSnrDb) ? null : verdict.WorstSnrDb;
        c.Logger.LogInformation("DirectML check for {Model}: {Verdict}; stems against the CPU {Stems} dB (at least {Min} dB), {Seconds:0.00}s.",
            d.Id, verdict.Passed ? "passed" : "failed", string.Join(", ", verdict.StemSnrDb.Select(v => v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture))),
            c.Options.SelfCheckMinSnrDb, checkSeconds);
        if (!verdict.Passed)
        {
            gpu.Dispose();
            return (null, verdict.Reason, referenceSeconds, checkSeconds, worst);
        }
        gpu.LoadSeconds = openSeconds;
        gpu.SelfCheckStemSnrDb = verdict.StemSnrDb;
        gpu.ResetTimings();
        return (gpu, null, referenceSeconds, checkSeconds, worst);
    }

    /// <summary>Opens a session on one provider and wraps it, or throws <see cref="EngineException"/> with the reason.</summary>
    private static OnnxWindowModel Open(LoadContext c, OnnxProvider provider, out double seconds)
    {
        var d = c.Descriptor;
        var spectral = new DemucsSpectral(d.SegmentSamples);
        var watch = Stopwatch.StartNew();
        OnnxNetwork network;
        try
        {
            var session = c.OpenSession(c.GraphPath, provider, c.Options);
            network = OnnxNetwork.Create(session, provider, d.Sources.Count, d.SegmentSamples, spectral.Bins, spectral.Frames);
        }
        catch (Exception ex) when (ex is OnnxRuntimeException or InvalidDataException or EntryPointNotFoundException or DllNotFoundException)
        {
            throw new EngineException($"The ONNX engine could not open {d.Id} on the {OnnxProviderNames.Name(provider)} provider: {OnnxText.FirstLine(ex.Message)}.", ex);
        }
        seconds = watch.Elapsed.TotalSeconds;
        return new OnnxWindowModel(network, spectral, d, c.Logger);
    }

    /// <inheritdoc />
    public void Infer(ReadOnlySpan<float> mix, Span<float> stems)
    {
        int per = 2 * Descriptor.SegmentSamples;
        if (mix.Length != per) throw new ArgumentException($"Expected {per} mix samples, got {mix.Length}.", nameof(mix));
        if (stems.Length != _wave.Length) throw new ArgumentException($"Expected {_wave.Length} stem samples, got {stems.Length}.", nameof(stems));

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            long t0 = Stopwatch.GetTimestamp();
            mix.CopyTo(_network.Mix);
            _spectral.Spec(_network.Mix, _network.Spec);
            long t1 = Stopwatch.GetTimestamp();
            try { _network.Run(); }
            catch (OnnxRuntimeException ex)
            {
                throw new EngineException($"The ONNX engine failed on a window ({OnnxProviderNames.Name(Provider)}): {OnnxText.FirstLine(ex.Message)}.", ex);
            }
            long t2 = Stopwatch.GetTimestamp();
            _spectral.ISpec(_network.SpecOut, Descriptor.Sources.Count, _wave);
            var wave = _wave.AsSpan();
            var time = _network.WaveOut.AsSpan();
            for (int i = 0; i < stems.Length; i++) stems[i] = time[i] + wave[i];
            long t3 = Stopwatch.GetTimestamp();
            _timings = new OnnxWindowTimings(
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
            _network.Dispose();
        }
        _logger.LogDebug("ONNX engine for {Model} released.", Descriptor.Id);
    }
}
