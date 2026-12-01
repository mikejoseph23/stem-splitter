using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Mac;

// Replaced by M15 and M17 (libstemcapture, Core Audio process taps). Own file so M9 and M17 never collide.

/// <summary>Placeholder until M15 and M17 build the capture shim binding.</summary>
public sealed class MacCaptureProvider : UnsupportedCaptureProvider
{
    /// <summary>Creates the placeholder.</summary>
    public MacCaptureProvider() : base("Capturing app or system audio is not built yet.") { }
}
