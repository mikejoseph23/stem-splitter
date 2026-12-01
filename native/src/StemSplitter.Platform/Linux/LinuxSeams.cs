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
    /// <summary>Creates the stub.</summary>
    public LinuxCaptureProvider() : base("Capturing app or system audio is not available on Linux in this version.") { }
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
