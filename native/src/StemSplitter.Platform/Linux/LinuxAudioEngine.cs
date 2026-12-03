using StemSplitter.Platform.Audio;

namespace StemSplitter.Platform.Linux;

/// <summary>
/// The Linux audio engine: <see cref="MiniAudioEngine"/> over <c>libstemaudio.so</c>. miniaudio talks to PulseAudio
/// (which PipeWire also serves through <c>pipewire-pulse</c>) and falls back to ALSA; it loads <c>libpulse</c> and
/// <c>libasound</c> at run time, so the library has no hard dependency on either. Device ids are PulseAudio's sink and
/// source names; a sink's monitor source (<c>&lt;sink&gt;.monitor</c>, "Monitor of …") is an input device like any other,
/// which is how <see cref="LinuxCaptureProvider"/> captures the system's sound. When the library is not built,
/// <see cref="MiniAudioEngine.Output"/> says so and nothing crashes.
/// </summary>
public sealed class LinuxAudioEngine : MiniAudioEngine
{
    /// <summary>Loads the shim.</summary>
    public LinuxAudioEngine() { }
}
