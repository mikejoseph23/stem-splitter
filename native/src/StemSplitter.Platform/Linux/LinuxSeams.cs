using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Linux;

// Linux is not a v1 target. These seams compile so the heads keep building for it, and each reports a
// reason a user can read instead of silently doing nothing.

/// <summary>Audio playback is not built for Linux yet.</summary>
public sealed class LinuxAudioEngine : UnsupportedAudioEngine
{
    /// <summary>Creates the stub.</summary>
    public LinuxAudioEngine() : base("Audio playback is not available on Linux in this version.") { }
}

/// <summary>Capture is not built for Linux yet.</summary>
public sealed class LinuxCaptureProvider : UnsupportedCaptureProvider
{
    /// <summary>What a port needs, as the sentence users and the commands show.</summary>
    public const string Reason =
        "Capturing app or system audio is not available on Linux yet; it needs a PipeWire capture of the app's output and rerouting its links so only the separated sound is heard.";

    /// <summary>Creates the stub.</summary>
    public LinuxCaptureProvider() : base(Reason) { }
}

/// <summary>Permissions are not wired for Linux yet.</summary>
public sealed class LinuxPermissions : UnsupportedPermissions
{
    /// <summary>Creates the stub.</summary>
    public LinuxPermissions() : base("Permission checks are not available on Linux in this version.") { }
}

/// <summary>Shell integration is not wired for Linux yet.</summary>
public sealed class LinuxShellIntegration : UnsupportedShellIntegration
{
    /// <summary>Creates the stub.</summary>
    public LinuxShellIntegration() : base("Revealing files and opening links is not available on Linux in this version.") { }
}

/// <summary>Updates are not built for Linux yet (an AppImage updater behind the same seam comes later).</summary>
public sealed class LinuxUpdates : NoUpdates
{
    /// <summary>What users and the menu see.</summary>
    public const string Reason = "Updates are not available on Linux in this version.";

    /// <summary>Creates the stub.</summary>
    public LinuxUpdates() : base(Reason) { }
}
