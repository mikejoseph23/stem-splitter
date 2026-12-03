using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Live;

/// <summary>
/// Something a capture provider can offer to clean up at startup: whatever an earlier run of the app left behind in the OS
/// (on macOS, leftover public process taps). The host calls it once, in the background, when it starts.
/// </summary>
public interface ICaptureCleanup
{
    /// <summary>Removes what an earlier run left behind. Returns how many things were removed. Never throws.</summary>
    int ReapLeftovers();
}

/// <summary>
/// A capture provider that silences the original sound for some kinds of capture only. macOS taps mute what they capture,
/// so a provider without this interface silences every kind; on Windows only an app can be turned down, never the whole
/// system.
/// </summary>
public interface ICaptureMuting
{
    /// <summary>True when the original sound of this kind of source is silenced while it is captured.</summary>
    bool SilencesSource(CaptureKind kind);
}
