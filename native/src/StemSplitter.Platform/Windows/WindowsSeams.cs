using StemSplitter.Core.Platform;
using StemSplitter.Platform.Audio;

namespace StemSplitter.Platform.Windows;

// Windows is not a v1 target. These seams compile so the heads keep building for it, and each reports a
// reason a user can read instead of silently doing nothing.

/// <summary>
/// The Windows audio engine: <see cref="MiniAudioEngine"/> over <c>stemaudio.dll</c> on WASAPI (shared mode, low
/// latency when the device allows it). The same shim code as macOS; only the backend differs. When the DLL is not built,
/// <see cref="MiniAudioEngine.Output"/> says so and nothing crashes.
/// </summary>
public sealed class WindowsAudioEngine : MiniAudioEngine
{
    /// <summary>Loads the shim.</summary>
    public WindowsAudioEngine() { }
}

/// <summary>Capture is not built for Windows yet.</summary>
public sealed class WindowsCaptureProvider : UnsupportedCaptureProvider
{
    /// <summary>What a port needs, as the sentence users and the commands show.</summary>
    public const string Reason =
        "Capturing app or system audio is not available on Windows yet; it needs WASAPI per-process loopback capture (Windows 10 version 2004 or later) and a way to silence the original app.";

    /// <summary>Creates the stub.</summary>
    public WindowsCaptureProvider() : base(Reason) { }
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

/// <summary>Updates are not built for Windows yet.</summary>
public sealed class WindowsUpdates : NoUpdates
{
    /// <summary>What users and the menu see.</summary>
    public const string Reason = "Updates are not available on Windows in this version.";

    /// <summary>Creates the stub.</summary>
    public WindowsUpdates() : base(Reason) { }
}
