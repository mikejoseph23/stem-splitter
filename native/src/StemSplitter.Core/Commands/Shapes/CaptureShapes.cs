namespace StemSplitter.Core.Commands.Shapes;

// Argument and result records for capture.sources, capture.start and capture.stop. The wire names match the ones the UI's
// UiCommandShapes expect: sources { kind, id, name }, capabilities { supported, reason }, permission states as words.

/// <summary>Something that can be captured. <c>capture.sources</c> lists them; <c>capture.start</c> takes the <see cref="Id"/>.</summary>
/// <param name="Kind"><c>app</c>, <c>system</c> or <c>input</c>.</param>
/// <param name="Id">Stable id for <c>capture.start</c>.</param>
/// <param name="Name">What the user sees.</param>
/// <param name="Idle">True for an app that is open but not playing: capturing it waits for it to play.</param>
public sealed record CaptureSourceInfo(string Kind, string Id, string Name, bool Idle = false);

/// <summary>Whether a kind of capture works here, and when it does not, why.</summary>
public sealed record CapabilityInfo(bool Supported, string? Reason = null);

/// <summary><c>capture.sources</c>: targets, what is supported here, and the permission states.</summary>
/// <param name="Sources">Apps (playing ones first, then open ones marked idle where that is supported), System and input devices.</param>
/// <param name="App">Whether one-app capture works here.</param>
/// <param name="System">Whether whole-system capture works here.</param>
/// <param name="Input">Whether capture from an input device works here.</param>
/// <param name="SystemAudioPermission"><c>granted</c>, <c>denied</c>, <c>notDetermined</c>, <c>unknown</c> or <c>unsupported</c>.</param>
/// <param name="MicrophonePermission">As <paramref name="SystemAudioPermission"/>.</param>
/// <param name="TierRefusal">When the tier refuses live capture, the tier's sentence; otherwise null.</param>
public sealed record CaptureSourcesResult(
    IReadOnlyList<CaptureSourceInfo> Sources,
    CapabilityInfo App,
    CapabilityInfo System,
    CapabilityInfo Input,
    string SystemAudioPermission,
    string MicrophonePermission,
    string? TierRefusal = null);

/// <summary>
/// <c>capture.start</c>: name one thing to capture. The command line gives <c>--app</c>, <c>--system</c>, <c>--input</c> or
/// <c>--simulate</c>; the app's source picker gives <see cref="Kind"/> and <see cref="Id"/> from <c>capture.sources</c>.
/// </summary>
public sealed record CaptureStartArgs
{
    [CommandArg("Capture one app by the name it has in `capture sources`. Its own sound is silenced; you hear the separated, delayed version.")]
    public string? App { get; init; }

    [CommandArg("Capture everything the system plays, except this app. The original sound is silenced on macOS; Windows and Linux keep playing it (on Linux, Stem Splitter must play to another output device).")]
    public bool System { get; init; }

    [CommandArg("Capture an input device by name or id (see `devices list --kind input`).")]
    public string? Input { get; init; }

    [CommandArg("Play an audio file into a session as if it were being captured, at real time. Nothing is silenced.", IsPath = true)]
    public string? Simulate { get; init; }

    [CommandArg("Keep this session's stems in the library when it stops, whatever the setting says.")]
    public bool? KeepStems { get; init; }

    /// <summary>From the source picker: <c>app</c>, <c>system</c> or <c>input</c>. Not on the command line.</summary>
    public string? Kind { get; init; }

    /// <summary>From the source picker: the id <c>capture.sources</c> gave. Not on the command line.</summary>
    public string? Id { get; init; }
}

/// <summary><c>capture.start</c>.</summary>
/// <param name="Source">What is captured, by its display name.</param>
/// <param name="Kind"><c>app</c>, <c>system</c>, <c>input</c> or <c>simulate</c>.</param>
/// <param name="DelaySeconds">How far behind the live sound the separated stems play, fixed for the session.</param>
/// <param name="KeepingStems">True when the session's stems are being written to the library.</param>
/// <param name="SourceMuted">True when the original sound is silenced while it is captured.</param>
public sealed record CaptureStartResult(string Source, string Kind, double DelaySeconds, bool KeepingStems, bool SourceMuted);

/// <summary><c>capture.stop</c>.</summary>
/// <param name="Source">What was captured.</param>
/// <param name="SecondsCaptured">How much was captured.</param>
/// <param name="LateWindows">Model windows that were not separated in time (played as silence where late).</param>
/// <param name="Kept">The library track the session became, when it kept its stems.</param>
/// <param name="RestoredTrack">The id of the file track that is open again, when one was open before the capture.</param>
public sealed record CaptureStopResult(string Source, double SecondsCaptured, long LateWindows, TrackWire? Kept, string? RestoredTrack);
