using Microsoft.ML.OnnxRuntime;

namespace StemSplitter.Engine.Onnx;

/// <summary>How the ONNX engine runs.</summary>
public sealed record OnnxWindowModelOptions
{
    /// <summary>Which provider to ask for. <see cref="OnnxProviderChoice.Auto"/>: DirectML when available and checked, else the CPU.</summary>
    public OnnxProviderChoice Provider { get; init; } = OnnxProviderChoice.Auto;

    /// <summary>The DirectML adapter index (0 is the system's default graphics card).</summary>
    public int DirectMLDeviceId { get; init; }

    /// <summary>
    /// The least SNR, in dB, every stem of the graphics card's check window must reach against the CPU provider's output
    /// for the same window. On BEAST's RTX 4070 Ti Super the worst stem is 63 dB: the CPU provider is the less exact of
    /// the two (about 69 dB from PyTorch on real clips, DirectML 89 dB or better), so the reference itself bounds this.
    /// DirectML's fusion bug gives about −160 dB. 45 dB keeps the product's 40 dB quality bar with a margin.
    /// </summary>
    public double SelfCheckMinSnrDb { get; init; } = 45;

    /// <summary>Threads for the CPU provider; 0 lets ONNX Runtime choose (one per physical core).</summary>
    public int CpuThreads { get; init; }
}

/// <summary>Opens an ONNX Runtime session on one provider, with the settings the D12 spike proved.</summary>
internal static class OnnxSessions
{
    /// <summary>
    /// DirectML's own graph fusion gives wrong (but repeatable) output for htdemucs: −98.7 dB against Python with defaults,
    /// 106.9 dB worst stem with this set (<c>docs/onnx-engine-spike.md</c>, "The fusion bug").
    /// </summary>
    public const string DisableDirectMLGraphFusion = "ep.dml.disable_graph_fusion";

    public static InferenceSession Open(string graphPath, OnnxProvider provider, OnnxWindowModelOptions options)
    {
        using var so = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
        };
        if (provider == OnnxProvider.DirectML)
        {
            // The DirectML provider needs both (ONNX Runtime's DirectML documentation).
            so.EnableMemoryPattern = false;
            so.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;
            so.AddSessionConfigEntry(DisableDirectMLGraphFusion, "1");
            so.AppendExecutionProvider_DML(options.DirectMLDeviceId);
        }
        else
        {
            // The CPU arena doubles the peak (7.8 GB against 3.8 GB on the spike's VM) for about 10% speed.
            so.EnableCpuMemArena = false;
            if (options.CpuThreads > 0) so.IntraOpNumThreads = options.CpuThreads;
        }
        return new InferenceSession(graphPath, so);
    }
}
