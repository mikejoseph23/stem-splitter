namespace StemSplitter.Engine.Python;

/// <summary>How to start the Python sidecar.</summary>
public sealed record PythonWindowModelOptions
{
    /// <summary>Model name as Demucs knows it; equals the model id in the library. Default <c>htdemucs</c>.</summary>
    public string Model { get; init; } = "htdemucs";

    /// <summary>Torch device (<c>mps</c>, <c>cpu</c>, ...), or null for the best available.</summary>
    public string? Device { get; init; }

    /// <summary>
    /// The interpreter from the setting <c>engine.python.path</c>, or null. When null the locator tries the
    /// <c>STEM_PYTHON</c> environment variable, then the repo's <c>.venv</c>.
    /// </summary>
    public string? PythonPath { get; init; }

    /// <summary>Start the sidecar with <c>--fake</c>: <c>mix / S</c> for every stem, no torch, no model load.</summary>
    public bool Fake { get; init; }

    /// <summary>Window length for <c>--fake</c>; null keeps the real 343980. Tests use a short one.</summary>
    public int? FakeSegmentSamples { get; init; }

    /// <summary>How long the sidecar may take to load the model and answer <c>hello</c>.</summary>
    public TimeSpan StartupTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>How long one window may take before the sidecar is considered hung and is restarted.</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromMinutes(2);
}
