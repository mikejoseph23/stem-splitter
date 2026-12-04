namespace StemSplitter.Core.Platform;

/// <summary>Output or input.</summary>
public enum DeviceKind
{
    /// <summary>A playback device.</summary>
    Output,

    /// <summary>A recording device (microphone, instrument interface).</summary>
    Input,
}

/// <summary>An audio device as the user knows it.</summary>
/// <param name="Id">Stable identifier the OS gives the device.</param>
/// <param name="Name">The name shown to the user.</param>
/// <param name="Kind">Output or input.</param>
/// <param name="IsDefault">True for the system default of its kind.</param>
public sealed record AudioDevice(string Id, string Name, DeviceKind Kind, bool IsDefault);

/// <summary>Everything <see cref="IAudioEngine.Open"/> needs.</summary>
/// <param name="OutputDeviceId">The playback device, or null for the system default.</param>
/// <param name="InputDeviceId">The input device for monitoring or capture, or null for none.</param>
/// <param name="StemCount">Number of stems per frame (4 for htdemucs).</param>
/// <param name="SampleRate">Always 44100 in v1; the engine converts to the device rate.</param>
/// <param name="UnstretchedStem">
/// A stem (0 based) that <see cref="IAudioEngine.SetSpeed"/> leaves out of the time stretch, or null: it is mixed in at
/// the frame being heard after the stretcher, so it is neither smeared nor delayed, but its frames still pass at the
/// speed (the caller writes it compressed by the speed to have it heard in output time). The count-in's click channel.
/// </param>
public sealed record AudioEngineConfig(
    string? OutputDeviceId,
    string? InputDeviceId,
    int StemCount,
    int SampleRate = 44100,
    int? UnstretchedStem = null);

/// <summary>A snapshot of what the output device has actually played.</summary>
/// <param name="FramesPlayed">Stem frames taken from the ring since the last <see cref="IAudioEngine.Flush"/> or Open.</param>
/// <param name="Generation">The generation of the audio currently being played.</param>
/// <param name="Underruns">How many times the device wanted audio and the ring was empty.</param>
/// <param name="OutputLatencySeconds">Time between a frame leaving the engine's mix and sounding (the device's latency, in seconds of output).</param>
/// <param name="HeldFrames">
/// Stem frames taken from the ring that the time stretcher holds and has not played yet (0 while it is bypassed: speed 1
/// and no transpose). The frame being
/// heard is <c>FramesPlayed - HeldFrames - OutputLatencySeconds * rate * Speed</c> (<see cref="Player.PlaybackSpeed.Heard"/>).
/// </param>
/// <param name="Speed">The playback speed being played (1 is normal).</param>
public readonly record struct PlaybackClock(
    long FramesPlayed,
    uint Generation,
    long Underruns,
    double OutputLatencySeconds,
    double HeldFrames = 0,
    double Speed = 1);

/// <summary>Where the audio device stands.</summary>
public enum AudioEngineStatus
{
    /// <summary>No device open.</summary>
    Closed,

    /// <summary>Open, callback not running.</summary>
    Stopped,

    /// <summary>The device callback is running.</summary>
    Running,

    /// <summary>The device went away (unplugged, or the OS stopped it). Open another device.</summary>
    Lost,
}

/// <summary>
/// The realtime audio seam. A C shim owns the device callback, the stem mixer, meters and input monitoring;
/// managed code only fills a lock-free ring. All stems travel in one interleaved frame (<c>StemCount * 2</c>
/// floats per frame) so they can never drift apart. Stem meters are post-fader, pre-master.
/// </summary>
public interface IAudioEngine : IAsyncDisposable
{
    /// <summary>Whether playback works here.</summary>
    Capability Output { get; }

    /// <summary>Whether input monitoring (an input device straight to the output) works here.</summary>
    Capability Monitoring { get; }

    /// <summary>Where the device stands. <see cref="AudioEngineStatus.Lost"/> makes <see cref="Output"/> unsupported with a readable reason.</summary>
    AudioEngineStatus Status { get; }

    /// <summary>
    /// Raised when <see cref="Status"/> changes, from a thread that is not the audio thread. Handlers must not call back
    /// into the engine for longer than a moment and must not throw.
    /// </summary>
    event Action<AudioEngineStatus>? StatusChanged;

    /// <summary>Lists devices of one kind.</summary>
    IReadOnlyList<AudioDevice> Devices(DeviceKind kind);

    /// <summary>Opens the output device (and the input device when one is named). Does not start the callback.</summary>
    void Open(AudioEngineConfig config);

    /// <summary>Closes the device. Queued audio is dropped at the next <see cref="Open"/>. Does nothing when nothing is open.</summary>
    void Close();

    /// <summary>Starts the device callback. Throws with a readable sentence when the device was lost.</summary>
    void Start();

    /// <summary>Stops the device callback. Queued audio stays queued.</summary>
    void Stop();

    /// <summary>
    /// Queues interleaved frames of <c>StemCount * 2</c> floats. Returns how many whole frames were accepted; audio
    /// tagged with a stale <paramref name="generation"/> is dropped (returns 0).
    /// </summary>
    int Write(ReadOnlySpan<float> stemFrames, uint generation);

    /// <summary>Drops queued audio and starts a new generation (seek, track change).</summary>
    void Flush(uint newGeneration);

    /// <summary>Sets a stem's gain (linear). Ramped over about 15 ms on the audio thread.</summary>
    void SetStemGain(int stem, float linear);

    /// <summary>Sets the master gain (linear).</summary>
    void SetMasterGain(float linear);

    /// <summary>Whether <see cref="SetSpeed"/> can play at a speed other than 1, and <see cref="SetTranspose"/> transpose, here.</summary>
    Capability TimeStretch { get; }

    /// <summary>
    /// Plays the stem mix slower or faster without changing its pitch (1 is normal, 0.5 half speed). Applies within a few
    /// milliseconds; queued audio is not dropped. <see cref="Clock"/> stays in stem frames. Throws
    /// <see cref="NotSupportedException"/> with <see cref="TimeStretch"/>'s reason for a speed other than 1 when it is
    /// unsupported, and <see cref="ArgumentOutOfRangeException"/> outside 0.25 to 2.
    /// </summary>
    void SetSpeed(double speed);

    /// <summary>
    /// Shifts the pitch of the stem mix by <paramref name="semitones"/> without changing its speed (0 is none, -1 a half
    /// step down), on the same time stretcher as <see cref="SetSpeed"/> and together with any speed. Applies within a few
    /// milliseconds; queued audio is not dropped. The <see cref="AudioEngineConfig.UnstretchedStem"/> is not transposed.
    /// While transposed at speed 1 the stretcher runs, so <see cref="PlaybackClock.HeldFrames"/> is not 0. Throws
    /// <see cref="NotSupportedException"/> with <see cref="TimeStretch"/>'s reason for a transpose other than 0 when it is
    /// unsupported, and <see cref="ArgumentOutOfRangeException"/> outside -24 to 24.
    /// </summary>
    void SetTranspose(double semitones);

    /// <summary>Turns input monitoring on or off and sets its gain (linear). Monitoring is a direct path with no stream delay.</summary>
    void SetMonitor(bool on, float linear);

    /// <summary>Reads and resets peak levels: one per stem (post-fader, pre-master), the monitor input, the master output.</summary>
    void ReadLevels(Span<float> stemPeaks, out float monitorPeak, out float masterPeak);

    /// <summary>Stem frames actually played, generation, underrun count, output latency.</summary>
    PlaybackClock Clock { get; }

    /// <summary>Reads the post-master stereo mix (interleaved frames) for recording. Returns frames read.</summary>
    int ReadRecordTap(Span<float> stereoFrames);

    /// <summary>Drops whatever the record and input taps hold, so the next read starts now. Call before a recording.</summary>
    void ResetTaps();

    /// <summary>Reads the raw input device (interleaved frames), for capture from a device. Returns frames read.</summary>
    int ReadInput(Span<float> frames);
}
