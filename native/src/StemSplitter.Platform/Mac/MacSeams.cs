using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Mac;

// macOS placeholders. Each class below is replaced by the milestone named in its comment, in its own file, so
// parallel workers never edit the same file:
//   MacAudioEngine      -> M9  (libstemaudio P/Invoke)
//   MacCaptureProvider  -> M15/M17 (libstemcapture, Core Audio process taps)
//   MacPermissions      -> M17 (microphone and system-audio prompts, from the app bundle only)
// Until then they report a capability reason like any other seam that cannot work.

/// <summary>Placeholder until M9 builds the audio shim binding.</summary>
public sealed class MacAudioEngine : UnsupportedAudioEngine
{
    /// <summary>Creates the placeholder.</summary>
    public MacAudioEngine() : base("Audio playback is not built yet.") { }
}

/// <summary>Placeholder until M15 and M17 build the capture shim binding.</summary>
public sealed class MacCaptureProvider : UnsupportedCaptureProvider
{
    /// <summary>Creates the placeholder.</summary>
    public MacCaptureProvider() : base("Capturing app or system audio is not built yet.") { }
}

/// <summary>Placeholder until M17 wires the permission prompts.</summary>
public sealed class MacPermissions : UnsupportedPermissions
{
    /// <summary>Creates the placeholder.</summary>
    public MacPermissions() : base("Permission checks are not built yet.") { }
}
