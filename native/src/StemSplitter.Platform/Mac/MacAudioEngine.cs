using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Mac;

// Replaced by M9 (libstemaudio P/Invoke). Edit this file only; the other macOS seams have their own.

/// <summary>Placeholder until M9 builds the audio shim binding.</summary>
public sealed class MacAudioEngine : UnsupportedAudioEngine
{
    /// <summary>Creates the placeholder.</summary>
    public MacAudioEngine() : base("Audio playback is not built yet.") { }
}
