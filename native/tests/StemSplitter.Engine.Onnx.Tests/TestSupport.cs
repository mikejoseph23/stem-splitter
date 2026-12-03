using Microsoft.ML.OnnxRuntime;
using StemSplitter.Core.Dsp;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Models;

namespace StemSplitter.Engine.Onnx.Tests;

/// <summary>A temp folder deleted on dispose.</summary>
internal sealed class TempDir : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("stem-onnx").FullName;

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Collects progress synchronously (System.Progress posts to the thread pool, so its order is not guaranteed).</summary>
internal sealed class ProgressLog : IProgress<EngineLoadProgress>
{
    private readonly List<EngineLoadProgress> _items = new();

    public IReadOnlyList<EngineLoadProgress> Items { get { lock (_items) return _items.ToList(); } }

    public IReadOnlyList<EngineLoadStage> Stages => Items.Select(p => p.Stage).ToList();

    public void Report(EngineLoadProgress value) { lock (_items) _items.Add(value); }
}

/// <summary>The tiny model installed in a model folder, and factories over it.</summary>
internal sealed class TinySetup : IDisposable
{
    public const int Segment = 8192;
    public const string Sha = "1234567890abcdef1234567890abcdef1234567890abcdef1234567890abcdef";
    private static readonly string[] Sources = { "drums", "bass", "other", "vocals" };

    private readonly TempDir _temp = new();

    public TinySetup()
    {
        var spectral = new DemucsSpectral(Segment);
        Bins = spectral.Bins;
        Frames = spectral.Frames;
        ModelDirectory = _temp.Combine("models", "tiny");
        GraphPath = System.IO.Path.Combine(ModelDirectory, "tiny.net.onnx");
        TinyOnnxModel.Write(GraphPath, Segment, Bins, Frames);
        // Wrong numbers with the right shapes: what a graphics card with a broken driver gives.
        BadGraphPath = _temp.Combine("bad", "tiny.net.onnx");
        TinyOnnxModel.Write(BadGraphPath, Segment, Bins, Frames, specGain: new[] { 0.5f, 0.25f, 0.125f, 0.07f });
    }

    public int Bins { get; }
    public int Frames { get; }
    public string ModelDirectory { get; }
    public string GraphPath { get; }
    public string BadGraphPath { get; }

    public static ModelEntry Entry(string fileName = "tiny.net.onnx", string? unpack = null) => new(
        "tiny", OnnxWindowModel.EngineKind, Sources, 44100, 2, Segment,
        new[] { new ModelFileEntry(fileName, "file:///nowhere/" + fileName, Sha, 0, unpack) }, "test");

    /// <summary>The runtime as this process has it, or one that claims DirectML (whose sessions <paramref name="open"/> decides).</summary>
    public static OnnxRuntimeInfo Runtime(bool directML) => OnnxRuntimeInfo.Probe() with { HasDirectML = directML };

    /// <summary>
    /// A factory whose "DirectML" sessions are CPU sessions of <paramref name="directMLGraph"/> (the good model, the bad
    /// one, or null to fail as a CPU-only runtime does), so the self-check and fallback run on any machine.
    /// </summary>
    public OnnxWindowModelFactory Factory(OnnxProviderChoice choice, bool claimDirectML, string? directMLGraph, List<OnnxProvider>? opened = null) =>
        new(new OnnxWindowModelOptions { Provider = choice }, null, () => Runtime(claimDirectML), (path, provider, options) =>
        {
            opened?.Add(provider);
            if (provider == OnnxProvider.Cpu) return OnnxSessions.Open(path, OnnxProvider.Cpu, options);
            if (directMLGraph is null) throw new EntryPointNotFoundException("Unable to find an entry point named 'OrtSessionOptionsAppendExecutionProvider_DML'");
            return OnnxSessions.Open(directMLGraph, OnnxProvider.Cpu, options);
        }, TimeProvider.System);

    /// <summary>What the engine must return for a mix: the spectrogram round trip of each gain plus the time branch.</summary>
    public float[] Expected(float[] mix)
    {
        var spectral = new DemucsSpectral(Segment);
        var spec = new float[spectral.SpecLength];
        spectral.Spec(mix, spec);
        int s = TinyOnnxModel.SpecGain.Length;
        var specOut = new float[s * spec.Length];
        for (int k = 0; k < s; k++)
            for (int i = 0; i < spec.Length; i++) specOut[k * spec.Length + i] = spec[i] * TinyOnnxModel.SpecGain[k];
        var wave = new float[s * 2 * Segment];
        spectral.ISpec(specOut, s, wave);
        var stems = new float[wave.Length];
        for (int k = 0; k < s; k++)
            for (int i = 0; i < 2 * Segment; i++)
                stems[k * 2 * Segment + i] = mix[i] * TinyOnnxModel.WaveGain[k] + wave[k * 2 * Segment + i];
        return stems;
    }

    public static float[] Mix(int seed)
    {
        var mix = new float[2 * Segment];
        for (int i = 0; i < mix.Length; i++) mix[i] = 0.5f * MathF.Sin(i * (0.01f + 0.003f * seed)) + 0.1f * MathF.Cos(i * 0.37f);
        return mix;
    }

    public void Dispose() => _temp.Dispose();
}

internal static class SessionExtensions
{
    /// <summary>Whether the native runtime in this test process loads (it does on the Mac through the CPU package, and on Windows).</summary>
    public static bool RuntimeLoads => OnnxRuntimeInfo.Probe().Problem is null;

    public static InferenceSession OpenCpu(string path) => OnnxSessions.Open(path, OnnxProvider.Cpu, new OnnxWindowModelOptions());
}
