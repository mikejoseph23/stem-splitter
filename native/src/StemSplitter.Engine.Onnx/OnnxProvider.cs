namespace StemSplitter.Engine.Onnx;

/// <summary>The ONNX Runtime execution provider a loaded model runs on.</summary>
public enum OnnxProvider
{
    /// <summary>DirectML on the graphics card (Windows only; <c>Microsoft.ML.OnnxRuntime.DirectML</c> 1.24.4).</summary>
    DirectML,

    /// <summary>ONNX Runtime's CPU provider, memory arena off. Runs everywhere the native runtime ships.</summary>
    Cpu,
}

/// <summary>Which provider to ask for.</summary>
public enum OnnxProviderChoice
{
    /// <summary>DirectML when the runtime has it and the load self-check passes, else the CPU. The default.</summary>
    Auto,

    /// <summary>DirectML; still checked at load, and the CPU runs instead when the check fails (the reason is kept).</summary>
    DirectML,

    /// <summary>The CPU provider only, no graphics card.</summary>
    Cpu,
}

/// <summary>Names for providers as they appear in <c>doctor</c>, <c>status</c>, benchmark reports and settings.</summary>
public static class OnnxProviderNames
{
    /// <summary>The environment variable the composition root reads to force a provider: <c>auto</c>, <c>directml</c> or <c>cpu</c>.</summary>
    public const string EnvironmentVariable = "STEM_ONNX_PROVIDER";

    /// <summary><c>directml</c> or <c>cpu</c>.</summary>
    public static string Name(OnnxProvider provider) => provider switch
    {
        OnnxProvider.DirectML => "directml",
        _ => "cpu",
    };

    /// <summary>A provider choice from its name (any case; <c>dml</c> is accepted for DirectML). Null or unknown is <see cref="OnnxProviderChoice.Auto"/>.</summary>
    public static OnnxProviderChoice ParseChoice(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "directml" or "dml" => OnnxProviderChoice.DirectML,
        "cpu" => OnnxProviderChoice.Cpu,
        _ => OnnxProviderChoice.Auto,
    };
}
