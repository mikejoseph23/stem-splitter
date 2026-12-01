using StemSplitter.ViewModels.State;

namespace StemSplitter.ViewModels.Mock;

/// <summary>
/// The knobs of the mock world, so every surface can be reached by hand (<c>--mock</c> shows them in a menu) and by
/// tests. Changing one takes effect on the next command or tick.
/// </summary>
public sealed class MockScenario
{
    /// <summary>The measured tier. CPU makes every track split first, and refuses live capture.</summary>
    public HardwareTier Tier { get; set; } = HardwareTier.Gpu;

    /// <summary>Separation speed as a multiple of realtime. 0.6 makes playback outrun separation (buffering).</summary>
    public double SeparationSpeed { get; set; } = 24;

    /// <summary><c>doctor</c> reports no <c>ffmpeg</c>, and opening a file fails with that reason.</summary>
    public bool FFmpegMissing { get; set; }

    /// <summary><c>doctor</c> reports the model is not installed, and opening a file fails with that reason.</summary>
    public bool ModelMissing { get; set; }

    /// <summary>The next <c>load</c> fails as an unreadable file would.</summary>
    public bool FailNextLoad { get; set; }

    /// <summary>The system-audio permission: granted, notDetermined (prompt on request) or denied.</summary>
    public string SystemAudioPermission { get; set; } = "granted";

    /// <summary>The microphone permission.</summary>
    public string MicrophonePermission { get; set; } = "granted";

    /// <summary>When set, app and system capture are not supported here, for this reason.</summary>
    public string? CaptureUnsupportedReason { get; set; }

    /// <summary>Show the first-run sheet on start.</summary>
    public bool FirstRun { get; set; }

    /// <summary>The fixed delay a live session reports.</summary>
    public double LiveDelaySeconds { get; set; } = 8.6;
}
