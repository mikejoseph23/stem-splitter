using StemSplitter.Core.Platform;
using StemSplitter.Core.Localization;

namespace StemSplitter.Platform.Linux;

// The Linux updates stub. Audio, capture, permissions and shell integration have files of their own
// (LinuxAudioEngine.cs, LinuxCaptureProvider.cs, LinuxPermissions.cs, LinuxShellIntegration.cs).

/// <summary>Updates are not built for Linux yet (an AppImage updater behind the same seam comes later).</summary>
public sealed class LinuxUpdates : NoUpdates
{
    /// <summary>What users and the menu see.</summary>
    public static string Reason => CoreText.Get("Updates.LinuxUnavailable");

    /// <summary>Creates the stub.</summary>
    public LinuxUpdates() : base(Reason) { }
}
