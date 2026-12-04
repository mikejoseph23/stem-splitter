namespace StemSplitter.Core.Platform;

/// <summary>What kind of thing is captured.</summary>
public enum CaptureKind
{
    /// <summary>One application's output.</summary>
    App,

    /// <summary>Everything the system plays.</summary>
    System,

    /// <summary>An input device such as a microphone or line input.</summary>
    InputDevice,
}

/// <summary>
/// Something that can be captured, named by what the user sees: an app's display name, "System", a device name.
/// Nothing in code, UI or docs names a specific streaming service.
/// </summary>
/// <param name="Kind">App, System or InputDevice.</param>
/// <param name="Id">Provider-specific stable id (bundle id, device id, or "system").</param>
/// <param name="DisplayName">The name shown to the user.</param>
/// <param name="Idle">
/// True for an app that is running but not playing audio right now. Capturing it waits for it to play and then follows
/// it. Only a provider that can do that lists idle apps; everything else is false.
/// </param>
public sealed record CaptureTarget(CaptureKind Kind, string Id, string DisplayName, bool Idle = false);

/// <summary>Options for <see cref="ICaptureProvider.Open"/>.</summary>
/// <param name="MuteSource">Silence the original so only the separated stems are heard. Defaults to true.</param>
public sealed record CaptureOptions(bool MuteSource = true);

/// <summary>The format of captured audio: device rate, float32, this many channels.</summary>
/// <param name="SampleRate">Frames per second.</param>
/// <param name="Channels">Channel count.</param>
public readonly record struct AudioFormat(int SampleRate, int Channels);

/// <summary>What a running capture reports besides audio.</summary>
public enum CaptureEventKind
{
    /// <summary>The source's sample rate or channel count changed.</summary>
    FormatChanged,

    /// <summary>The device behind the capture changed.</summary>
    DeviceChanged,

    /// <summary>The captured app quit.</summary>
    SourceQuit,

    /// <summary>Only silence has arrived for a while; a denied permission looks like this.</summary>
    SilenceSuspected,
}

/// <summary>A change notification from a capture stream.</summary>
/// <param name="Kind">What happened.</param>
/// <param name="Message">A sentence for the user, or null.</param>
public sealed record CaptureEvent(CaptureEventKind Kind, string? Message = null);

/// <summary>Finds and opens capture sources. The macOS implementation uses Core Audio process taps (14.2 and later).</summary>
public interface ICaptureProvider
{
    /// <summary>Whether this kind of capture works here.</summary>
    Capability Supports(CaptureKind kind);

    /// <summary>Audible apps, "System" and input devices; where the provider can wait for an app to play, idle apps too (<see cref="CaptureTarget.Idle"/>).</summary>
    Task<IReadOnlyList<CaptureTarget>> ListTargetsAsync();

    /// <summary>Reads the permission state for this kind of capture without prompting.</summary>
    Task<PermissionState> CheckPermissionAsync(CaptureKind kind);

    /// <summary>Opens a capture stream. The caller starts it.</summary>
    ICaptureStream Open(CaptureTarget target, CaptureOptions options);
}

/// <summary>A running or stopped capture.</summary>
public interface ICaptureStream : IDisposable
{
    /// <summary>Device rate, float32, channel count.</summary>
    AudioFormat Format { get; }

    /// <summary>Starts capturing.</summary>
    void Start();

    /// <summary>Stops capturing and releases the mute, if any.</summary>
    void Stop();

    /// <summary>Non-blocking read from a native ring. Returns floats read (interleaved).</summary>
    int Read(Span<float> interleaved);

    /// <summary>Format or device change, source quit, silence suspected.</summary>
    event Action<CaptureEvent> Changed;
}
