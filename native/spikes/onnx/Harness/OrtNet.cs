using Microsoft.ML.OnnxRuntime;

namespace Harness;

public sealed record OrtConfig(string Provider, int Threads, int DmlDevice, string Extra, string Opt = "all", string DmlOptions = "");

/// <summary>Route 2: network only on ONNX Runtime; STFT and iSTFT in C# (HtdemucsStft).</summary>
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
        Name = $"ort-net/{cfg.Provider}" + (cfg.Provider == "dml" ? $"/{cfg.DmlDevice}" : "");
        _session = Create(path, cfg);
        _specOut = new float[sources * 4 * Bins * Frames];
        _waveOut = new float[sources * 2 * Seg];
        _mixVal = OrtValue.CreateTensorValueFromMemory(_mix, new long[] { 1, 2, Seg });
        _specVal = OrtValue.CreateTensorValueFromMemory(_spec, new long[] { 1, 4, Bins, Frames });
        _specOutVal = OrtValue.CreateTensorValueFromMemory(_specOut, new long[] { 1, sources, 4, Bins, Frames });
        _waveOutVal = OrtValue.CreateTensorValueFromMemory(_waveOut, new long[] { 1, sources, 2, Seg });
    }

    public static InferenceSession Create(string path, OrtConfig cfg)
    {
        var so = new SessionOptions
        {
            GraphOptimizationLevel = cfg.Opt switch
            {
                "none" => GraphOptimizationLevel.ORT_DISABLE_ALL,
                "basic" => GraphOptimizationLevel.ORT_ENABLE_BASIC,
                "extended" => GraphOptimizationLevel.ORT_ENABLE_EXTENDED,
                _ => GraphOptimizationLevel.ORT_ENABLE_ALL,
            },
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
        };
        if (cfg.Threads > 0) so.IntraOpNumThreads = cfg.Threads;
        // D12_NO_ARENA=1: no CPU memory arena (smaller peak memory; checked on the 8 GB VM).
        if (Environment.GetEnvironmentVariable("D12_NO_ARENA") == "1") so.EnableCpuMemArena = false;
        if (Environment.GetEnvironmentVariable("D12_PROFILE") is { Length: > 0 } prof)
        {
            so.EnableProfiling = true;            // ONNX Runtime's per-node trace (JSON) for finding hot operators
            so.ProfileOutputPathPrefix = prof;
        }
        // --ep key=value,... adds session config entries (for example session.disable_cpu_ep_fallback=1).
        foreach (var kv in cfg.Extra.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = kv.Split('=', 2);
            so.AddSessionConfigEntry(p[0], p[1]);
        }
        if (cfg.Provider == "dml")
        {
#if DML
            // DirectML needs these two (ONNX Runtime's DirectML provider documentation).
            so.EnableMemoryPattern = false;
            so.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;
            if (cfg.DmlOptions.Length == 0) so.AppendExecutionProvider_DML(cfg.DmlDevice);
            else
            {
                // --dml-opts key=value,... (for example disable_metacommands=true) through the generic API.
                var o = new Dictionary<string, string> { ["device_id"] = cfg.DmlDevice.ToString() };
                foreach (var kv in cfg.DmlOptions.Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    var p = kv.Split('=', 2);
                    o[p[0]] = p[1];
                }
                so.AppendExecutionProvider("DML", o);
            }
#else
            throw new PlatformNotSupportedException("DirectML is in the win-x64 build only.");
#endif
        }
        else if (cfg.Provider != "cpu") throw new ArgumentException($"unknown provider {cfg.Provider}");
        return new InferenceSession(path, so);
    }

    public string Name { get; }
    public int Sources { get; }

    /// <summary>The network alone on the current spectrogram buffers (for contention threads).</summary>
    public void RunNetwork() => _session.Run(_run, new[] { "mix", "spec" }, new[] { _mixVal, _specVal },
        new[] { "spec_out", "wave_out" }, new[] { _specOutVal, _waveOutVal });

    public void Infer(ReadOnlySpan<float> mix, Span<float> stems)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        mix.CopyTo(_mix);
        _stft.Spec(_mix, _spec);
        long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
        RunNetwork();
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
        if (Environment.GetEnvironmentVariable("D12_PROFILE") is { Length: > 0 }) Console.WriteLine("profile " + _session.EndProfiling());
        _run.Dispose(); _session.Dispose();
    }
}
