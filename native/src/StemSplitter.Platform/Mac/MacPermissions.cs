using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Mac;

// Replaced by M17 (microphone and system-audio prompts, from the app bundle only).

/// <summary>Placeholder until M17 wires the permission prompts.</summary>
public sealed class MacPermissions : UnsupportedPermissions
{
    /// <summary>Creates the placeholder.</summary>
    public MacPermissions() : base("Permission checks are not built yet.") { }
}
