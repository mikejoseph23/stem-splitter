using StemSplitter.Core.Platform;
using StemSplitter.Platform.Audio;

namespace StemSplitter.Platform.Windows;

// The Windows audio engine. Capture, permissions, shell integration, the tool folders and updates have files of their own
// (WindowsCaptureProvider.cs, WindowsPermissions.cs, WindowsShellIntegration.cs, WindowsToolFolders.cs, Updates/).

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
