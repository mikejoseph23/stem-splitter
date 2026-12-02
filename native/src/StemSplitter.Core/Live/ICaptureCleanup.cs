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
