using Microsoft.ML.OnnxRuntime;

namespace Harness;

public sealed record OrtConfig(string Provider, string Units, string CacheDir, int Threads, string Extra = "");

static class OrtSessions
{
    public static InferenceSession Create(string path, OrtConfig cfg)
    {
        var so = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
        };
        if (cfg.Threads > 0) so.IntraOpNumThreads = cfg.Threads;
        if (cfg.Provider == "coreml")
        {
            Directory.CreateDirectory(cfg.CacheDir);
            var o = new Dictionary<string, string>
            {
                ["ModelFormat"] = "MLProgram",
                ["MLComputeUnits"] = cfg.Units,
                ["RequireStaticInputShapes"] = "1",
                ["ModelCacheDirectory"] = cfg.CacheDir,
            };
            // --ep Key=Value,Key=Value overrides or adds provider options.
            foreach (var kv in cfg.Extra.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var p = kv.Split('=', 2);
                o[p[0]] = p[1];
            }
            so.AppendExecutionProvider("CoreML", o);
        }
        return new InferenceSession(path, so);
    }
}

/// <summary>Route 1: whole window in one graph (STFT built from convolutions).</summary>
public sealed class OrtFullModel : IWindowModel
{
    readonly InferenceSession _session;
    readonly float[] _in = new float[2 * Grid.Seg];
    readonly float[] _out;
    readonly OrtValue _inVal, _outVal;
    readonly RunOptions _run = new();

    public OrtFullModel(string path, OrtConfig cfg, int sources = 4)
    {
        Sources = sources;
        Name = $"ort-full/{cfg.Provider}" + (cfg.Provider == "coreml" ? $"/{cfg.Units}" : "");
        _session = OrtSessions.Create(path, cfg);
        _out = new float[sources * 2 * Grid.Seg];
        _inVal = OrtValue.CreateTensorValueFromMemory(_in, new long[] { 1, 2, Grid.Seg });
        _outVal = OrtValue.CreateTensorValueFromMemory(_out, new long[] { 1, sources, 2, Grid.Seg });
    }

    public string Name { get; }
    public int Sources { get; }

    public void Infer(ReadOnlySpan<float> mix, Span<float> stems)
    {
        mix.CopyTo(_in);
        _session.Run(_run, new[] { "mix" }, new[] { _inVal }, new[] { "stems" }, new[] { _outVal });
        _out.CopyTo(stems);
    }

    public void Dispose()
    {
        _inVal.Dispose(); _outVal.Dispose(); _run.Dispose(); _session.Dispose();
    }
}

/// <summary>Route 2: network only; STFT and iSTFT in C# (HtdemucsStft).</summary>
public sealed class OrtNetModel : IWindowModel
{
    const int Seg = Grid.Seg, Bins = HtdemucsStft.Bins, Frames = HtdemucsStft.Frames;
    readonly InferenceSession _session;
    readonly HtdemucsStft _stft = new();
    readonly float[] _mix = new float[2 * Seg];
    readonly float[] _spec = new float[4 * Bins * Frames];
    readonly float[] _specOut, _waveOut;
    readonly OrtValue _mixVal, _specVal, _specOutVal, _waveOutVal;
    readonly RunOptions _run = new();
    public double StftSeconds, NetSeconds, IstftSeconds;

    public OrtNetModel(string path, OrtConfig cfg, int sources = 4)
    {
        Sources = sources;
        Name = $"ort-net/{cfg.Provider}" + (cfg.Provider == "coreml" ? $"/{cfg.Units}" : "");
        _session = OrtSessions.Create(path, cfg);
        _specOut = new float[sources * 4 * Bins * Frames];
        _waveOut = new float[sources * 2 * Seg];
        _mixVal = OrtValue.CreateTensorValueFromMemory(_mix, new long[] { 1, 2, Seg });
        _specVal = OrtValue.CreateTensorValueFromMemory(_spec, new long[] { 1, 4, Bins, Frames });
        _specOutVal = OrtValue.CreateTensorValueFromMemory(_specOut, new long[] { 1, sources, 4, Bins, Frames });
        _waveOutVal = OrtValue.CreateTensorValueFromMemory(_waveOut, new long[] { 1, sources, 2, Seg });
    }

    public string Name { get; }
    public int Sources { get; }

    public void Infer(ReadOnlySpan<float> mix, Span<float> stems)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        mix.CopyTo(_mix);
        _stft.Spec(_mix, _spec);
        long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
        _session.Run(_run, new[] { "mix", "spec" }, new[] { _mixVal, _specVal },
            new[] { "spec_out", "wave_out" }, new[] { _specOutVal, _waveOutVal });
        long t2 = System.Diagnostics.Stopwatch.GetTimestamp();
        _waveOut.CopyTo(stems);
        _stft.ISpecAdd(_specOut, Sources, stems);
        long t3 = System.Diagnostics.Stopwatch.GetTimestamp();
        StftSeconds += System.Diagnostics.Stopwatch.GetElapsedTime(t0, t1).TotalSeconds;
        NetSeconds += System.Diagnostics.Stopwatch.GetElapsedTime(t1, t2).TotalSeconds;
        IstftSeconds += System.Diagnostics.Stopwatch.GetElapsedTime(t2, t3).TotalSeconds;
    }

    public void Dispose()
    {
        _mixVal.Dispose(); _specVal.Dispose(); _specOutVal.Dispose(); _waveOutVal.Dispose();
        _run.Dispose(); _session.Dispose();
    }
}
