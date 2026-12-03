using StemSplitter.Core.Platform;
using StemSplitter.Platform.Audio;

namespace StemSplitter.Platform.Windows;

// The Windows audio engine and the updates stub. Capture, permissions, shell integration and the tool folders have files
// of their own (WindowsCaptureProvider.cs, WindowsPermissions.cs, WindowsShellIntegration.cs, WindowsToolFolders.cs).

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

/// <summary>Updates are not built for Windows yet.</summary>
public sealed class WindowsUpdates : NoUpdates
{
    /// <summary>What users and the menu see.</summary>
    public const string Reason = "Updates are not available on Windows in this version.";

    /// <summary>Creates the stub.</summary>
    public WindowsUpdates() : base(Reason) { }
}
