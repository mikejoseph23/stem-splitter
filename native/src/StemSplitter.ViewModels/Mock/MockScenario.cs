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

    /// <summary>The apps that may ask for splits; none to begin with.</summary>
    public List<Commands.AllowedAppInfo> AllowedApps { get; } = [];

    /// <summary>What <c>library.share</c> says. Turning it on in the mock moves the made-up songs at once.</summary>
    public Commands.SharingInfo Sharing { get; set; } = new("off", "~/Music/Shared Song Library", 34, 13_314_398_618);

    /// <summary>When set, sharing can't be turned on now, for this reason.</summary>
    public string? SharingProblem { get; set; }

    /// <summary>Show the first-run sheet on start.</summary>
    public bool FirstRun { get; set; }

    /// <summary>No steady beat is detected: no grid, no tempo until one is tapped or typed (the presets are dimmed).</summary>
    public bool NoSteadyBeat { get; set; }

    /// <summary>The grid is not trusted in a drumless break from 45 % to 55 % of the song (nothing is drawn or snapped there).</summary>
    public bool PatchyGrid { get; set; }

    /// <summary>The tempo is detected from the bass and other parts (weak drums) rather than the drums.</summary>
    public bool TempoFromOthers { get; set; }

    /// <summary>The audio engine cannot stretch time: the speed trainer refuses with the engine's sentence.</summary>
    public bool NoTimeStretch { get; set; }

    /// <summary>The fixed delay a live session reports.</summary>
    public double LiveDelaySeconds { get; set; } = 8.6;

    // ---- the model setup (D8)

    /// <summary>When the user agreed to the model download, or null for no recorded yes (the consent step shows).</summary>
    public DateTimeOffset? ModelConsentUtc { get; set; }

    /// <summary>Bytes of an interrupted model download waiting to resume.</summary>
    public long ModelPartialBytes { get; set; }

    /// <summary>
    /// The next model setup fails with this error code (<c>network</c>, <c>sourceGone</c>, <c>hashMismatch</c>,
    /// <c>diskFull</c>, ...), as the real command would; null succeeds.
    /// </summary>
    public string? ModelSetupFailure { get; set; }

    /// <summary>When set, a model setup stops part way through the download (0 to 1) and waits there until cancelled.</summary>
    public double? ModelSetupHoldAt { get; set; }
}
