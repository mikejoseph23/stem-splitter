using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Windows;

// Windows is not a v1 target. These seams compile so the heads keep building for it, and each reports a
// reason a user can read instead of silently doing nothing.

/// <summary>Audio playback is not built for Windows yet.</summary>
public sealed class WindowsAudioEngine : UnsupportedAudioEngine
{
    /// <summary>Creates the stub.</summary>
    public WindowsAudioEngine() : base("Audio playback is not available on Windows in this version.") { }
}

/// <summary>Capture is not built for Windows yet.</summary>
public sealed class WindowsCaptureProvider : UnsupportedCaptureProvider
{
    /// <summary>Creates the stub.</summary>
    public WindowsCaptureProvider() : base("Capturing app or system audio is not available on Windows in this version.") { }
}

/// <summary>Permissions are not wired for Windows yet.</summary>
public sealed class WindowsPermissions : UnsupportedPermissions
{
    /// <summary>Creates the stub.</summary>
    public WindowsPermissions() : base("Permission checks are not available on Windows in this version.") { }
}

/// <summary>Shell integration is not wired for Windows yet.</summary>
public sealed class WindowsShellIntegration : UnsupportedShellIntegration
{
    /// <summary>Creates the stub.</summary>
    public WindowsShellIntegration() : base("Revealing files and opening links is not available on Windows in this version.") { }
}
