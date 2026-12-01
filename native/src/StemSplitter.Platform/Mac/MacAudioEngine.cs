using StemSplitter.Platform.Audio;

namespace StemSplitter.Platform.Mac;

/// <summary>
/// The macOS audio engine: <see cref="MiniAudioEngine"/> over <c>libstemaudio</c> on Core Audio. When the library is not
/// built, <see cref="MiniAudioEngine.Output"/> says so and nothing crashes.
/// </summary>
public sealed class MacAudioEngine : MiniAudioEngine
{
    /// <summary>Loads the shim.</summary>
    public MacAudioEngine() { }
}
