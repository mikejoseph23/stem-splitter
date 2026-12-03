using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Linux;

// The Linux updates stub. Audio, capture, permissions and shell integration have files of their own
// (LinuxAudioEngine.cs, LinuxCaptureProvider.cs, LinuxPermissions.cs, LinuxShellIntegration.cs).

/// <summary>Updates are not built for Linux yet (an AppImage updater behind the same seam comes later).</summary>
public sealed class LinuxUpdates : NoUpdates
{
    /// <summary>What users and the menu see.</summary>
    public const string Reason = "Updates are not available on Linux in this version.";

    /// <summary>Creates the stub.</summary>
    public LinuxUpdates() : base(Reason) { }
}
