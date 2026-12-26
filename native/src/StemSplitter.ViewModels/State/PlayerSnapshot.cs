using System.Text.Json.Serialization;

namespace StemSplitter.ViewModels.State;

// The player state snapshot as the view models need it. M10 owns the real one in the core (Player State and Mixer
// Rules in the plan); until it lands, these types are the UI's side of that contract. They mirror the JSON snapshot
// field for field, so M10 can either produce these records or map its own type onto them in one place.

/// <summary>File playback or a live capture.</summary>
public enum PlayerMode
{
    /// <summary>Playing a track from the library.</summary>
    File,

    /// <summary>Playing a live capture, delayed by the session's fixed delay.</summary>
    Live,
}

/// <summary>What the player is doing. Mirrors <c>status</c> in the snapshot.</summary>
public enum PlayerStatus
{
    /// <summary>No track open.</summary>
    Empty,

    /// <summary>A track is opening or its first chunk is separating.</summary>
    Loading,

    /// <summary>CPU tier: the whole track separates before it can play.</summary>
    Splitting,

    /// <summary>Loaded and ready to play.</summary>
    Ready,

    /// <summary>Playing.</summary>
    Playing,

    /// <summary>Paused.</summary>
    Paused,

    /// <summary>Waiting for the chunk under the playhead to separate.</summary>
    Buffering,

    /// <summary>Played to the end. Play starts again from the top.</summary>
    Ended,

    /// <summary>Stopped by an error; <see cref="PlayerSnapshot.Error"/> says why.</summary>
    Error,
}

/// <summary>The hardware tier the first-run calibration measured.</summary>
public enum HardwareTier
{
    /// <summary>Separates faster than realtime: plays while it splits, live capture offered.</summary>
    Gpu,

    /// <summary>Too slow to play while splitting: split first, then play. No live capture.</summary>
    Cpu,
}

/// <summary>A track as the web contract's <c>TrackInfo</c> describes it, plus the library's <c>kind</c>.</summary>
public sealed record TrackInfo
{
    [JsonPropertyName("id")] public required string Id { get; init; }
    [JsonPropertyName("title")] public required string Title { get; init; }
    [JsonPropertyName("model")] public string Model { get; init; } = "htdemucs";
    [JsonPropertyName("sources")] public required IReadOnlyList<string> Sources { get; init; }
    [JsonPropertyName("samplerate")] public int SampleRate { get; init; } = 44100;
    [JsonPropertyName("num_samples")] public long NumSamples { get; init; }
    [JsonPropertyName("duration")] public double Duration { get; init; }
    [JsonPropertyName("chunk_samples")] public int ChunkSamples { get; init; } = 441000;
    [JsonPropertyName("num_chunks")] public int NumChunks { get; init; }
    [JsonPropertyName("chunks_ready")] public IReadOnlyList<bool> ChunksReady { get; init; } = [];
    [JsonPropertyName("complete")] public bool Complete { get; init; }

    /// <summary><c>"file"</c> or <c>"capture"</c> (a kept live session). Missing means a file.</summary>
    [JsonPropertyName("kind")] public string Kind { get; init; } = "file";

    /// <summary>Last-used time (UTC), for the library drawer's order and its "2 days ago".</summary>
    [JsonPropertyName("used")] public DateTimeOffset? LastUsed { get; init; }

    /// <summary>Never removed to make room (<c>library.list</c> only).</summary>
    [JsonPropertyName("kept")] public bool Kept { get; init; }

    /// <summary>Deleting it also takes it away from Play Music Online (<c>library.list</c> only).</summary>
    [JsonPropertyName("shared")] public bool Shared { get; init; }

    /// <summary>It has added parts or saved versions (<c>library.list</c> only).</summary>
    [JsonPropertyName("own_work")] public bool OwnWork { get; init; }

    /// <summary>What it uses on disk (<c>library.list</c> only).</summary>
    [JsonPropertyName("bytes")] public long Bytes { get; init; }

    /// <summary>Seconds of audio per chunk.</summary>
    [JsonIgnore] public double ChunkSeconds => SampleRate > 0 ? (double)ChunkSamples / SampleRate : 10;

    /// <summary>True for a captured live session kept in the library.</summary>
    [JsonIgnore] public bool IsCapture => string.Equals(Kind, "capture", StringComparison.Ordinal);
}

/// <summary>One stem's mixer settings.</summary>
public sealed record StemSnapshot(string Name, double GainDb, bool Mute, bool Solo);

/// <summary>What a live session's latest notice is about. Mirrors the core's capture event kinds.</summary>
public enum LiveNoticeKind
{
    /// <summary>The source's sample rate or channel count changed; the capture carries on.</summary>
    FormatChanged,

    /// <summary>The device behind the capture changed; the capture carries on.</summary>
    DeviceChanged,

    /// <summary>The captured app quit.</summary>
    SourceQuit,

    /// <summary>Only silence has arrived for a while (a denied permission looks like this).</summary>
    SilenceSuspected,
}

/// <summary>The live session, or null in file mode.</summary>
/// <param name="Source">What is captured, by its display name ("System", an app, a device).</param>
/// <param name="DelaySeconds">The session's fixed delay, decided when it started.</param>
/// <param name="KeepingStems">True when the session's stems are being written to the library.</param>
/// <param name="SecondsCaptured">Seconds captured since the session started. While it is under the delay, nothing has come out yet.</param>
/// <param name="AtLiveEdge">True while playback follows the live edge; false while replaying earlier audio of a kept session.</param>
/// <param name="LateWindows">Model windows that were not separated in time (played as silence where late).</param>
/// <param name="Notice">The latest thing the capture reported, as a sentence, or null.</param>
/// <param name="NoticeKind">What <paramref name="Notice"/> is about.</param>
public sealed record LiveSnapshot(
    string Source,
    double DelaySeconds,
    bool KeepingStems,
    double SecondsCaptured = 0,
    bool AtLiveEdge = true,
    long LateWindows = 0,
    string? Notice = null,
    LiveNoticeKind? NoticeKind = null);

/// <summary>Input monitoring.</summary>
public sealed record MonitorSnapshot(string? Device, bool On, double GainDb)
{
    /// <summary>No device chosen, monitoring off, unity gain.</summary>
    public static MonitorSnapshot Off { get; } = new(null, false, 0);
}

/// <summary>Recording of the output mix.</summary>
/// <param name="Active">True while recording.</param>
/// <param name="Path">The file being written, or the last one written once stopped.</param>
/// <param name="Seconds">Elapsed seconds of the current (or last) recording.</param>
/// <param name="Error">Why a recording stopped by itself (disk full, device gone), or null.</param>
public sealed record RecordingSnapshot(bool Active, string? Path, double Seconds, string? Error = null)
{
    /// <summary>Not recording and nothing recorded.</summary>
    public static RecordingSnapshot Idle { get; } = new(false, null, 0);
}

/// <summary>What a loop's edges sit on in the beat grid. Mirrors the core's <c>LoopSnap</c>.</summary>
public enum LoopSnap
{
    /// <summary>Neither beats nor bars: the loop is shown by its times.</summary>
    Off,

    /// <summary>Beats.</summary>
    Beat,

    /// <summary>Bar starts: the loop is shown by its length in bars.</summary>
    Bar,
}

/// <summary>The A/B loop of the open track.</summary>
/// <param name="Start">Where the loop starts, in seconds.</param>
/// <param name="End">Where it ends, in seconds.</param>
/// <param name="On">True while looping; a loop that is off stays set.</param>
/// <param name="Snap">What both edges sit on in the beat grid now.</param>
/// <param name="Bars">The length in whole bars when both edges are on the grid and it spans a whole number of bars, else null.</param>
public sealed record LoopSnapshot(double Start, double End, bool On, LoopSnap Snap = LoopSnap.Off, int? Bars = null);

/// <summary>Where the count-in's tempo comes from. Mirrors the core's <c>TempoSource</c>.</summary>
public enum TempoSource
{
    /// <summary>No tempo: a count-in play has a pre-roll instead of clicks.</summary>
    None,

    /// <summary>Detected from the drums.</summary>
    Detected,

    /// <summary>Tapped or typed: overrides the detected tempo.</summary>
    Tapped,
}

/// <summary>The count-in: the settings, where the tempo comes from, and which beat is sounding.</summary>
/// <param name="On">True when pressing play counts in first.</param>
/// <param name="Beats">How many clicks before the music.</param>
/// <param name="Bpm">The tempo in effect.</param>
/// <param name="FromLoopStart">True when play starts from a loop's start while the playhead is inside a loop that is on.</param>
/// <param name="Beat">The beat sounding now (1 to Beats), or 0 when not counting in.</param>
/// <param name="Source">Where the tempo comes from; none means a pre-roll instead of clicks.</param>
/// <param name="DetectedBpm">The tempo detected from the drums, or null when none yet.</param>
/// <param name="Confidence">How sure the detection is, 0 to 1.</param>
public sealed record CountInSnapshot(bool On, int Beats, double Bpm, bool FromLoopStart, int Beat,
    TempoSource Source = TempoSource.None, double? DetectedBpm = null, double Confidence = 0);

/// <summary>Which separated audio the detected grid came from. Mirrors the core's <c>TempoOrigin</c>.</summary>
public enum TempoOrigin
{
    /// <summary>The drums stem.</summary>
    Drums,

    /// <summary>The other instruments, where the drums are missing or too weak.</summary>
    Others,
}

/// <summary>The half or double correction of the tempo. Mirrors the core's <c>TempoFactor</c>.</summary>
public enum TempoFactor
{
    /// <summary>The tempo halved.</summary>
    Half,

    /// <summary>As detected, tapped or typed.</summary>
    Normal,

    /// <summary>The tempo doubled.</summary>
    Double,
}

/// <summary>The tempo and beat grid of the open track (the beats themselves come from <c>tempo.grid</c>).</summary>
/// <param name="Bpm">The tempo in effect, or null when there is none.</param>
/// <param name="Source">Detected, tapped (any correction), or none.</param>
/// <param name="DetectedFrom">Where the detected grid came from, or null when nothing usable was detected.</param>
/// <param name="Confidence">How sure the detection is, 0 to 1.</param>
/// <param name="BeatsPerBar">Beats in a bar.</param>
/// <param name="BarStart">Where bar 1 starts, in seconds, or null with no beats.</param>
/// <param name="NudgeMs">How far the grid is moved, in milliseconds (negative: earlier).</param>
/// <param name="Revision">Changes whenever the beats, bars or trusted stretches change: ask <c>tempo.grid</c> again.</param>
/// <param name="Factor">The track's half or double correction (the popover's ½× and 2× light from it).</param>
public sealed record TempoSnapshot(double? Bpm, TempoSource Source, TempoOrigin? DetectedFrom, double Confidence, int BeatsPerBar,
    double? BarStart, double NudgeMs, long Revision, TempoFactor Factor = TempoFactor.Normal);

/// <summary>The speed trainer (mirrors the core's <c>PlayerTrainer</c>); null until it is started on the open track.</summary>
/// <param name="On">True while it runs.</param>
/// <param name="Start">The first speed, in percent.</param>
/// <param name="Step">The step, in percent.</param>
/// <param name="Every">Passes at each speed.</param>
/// <param name="Target">The last speed, in percent.</param>
/// <param name="Pass">Which pass at the current speed is playing, from 1; at the target, the passes played there.</param>
/// <param name="PassesLeft">Passes until the target, counting the one playing; 0 at the target.</param>
/// <param name="Done">True once at the target.</param>
public sealed record TrainerSnapshot(bool On, int Start, int Step, int Every, int Target, int Pass, int PassesLeft, bool Done);

/// <summary>The whole player state, mirroring the snapshot JSON in the plan.</summary>
public sealed record PlayerSnapshot
{
    public PlayerMode Mode { get; init; } = PlayerMode.File;
    public PlayerStatus Status { get; init; } = PlayerStatus.Empty;
    public double Position { get; init; }
    public double Duration { get; init; }
    public TrackInfo? Track { get; init; }
    public IReadOnlyList<bool> ChunksReady { get; init; } = [];
    public IReadOnlyList<StemSnapshot> Stems { get; init; } = [];
    public double MasterDb { get; init; }

    /// <summary>Soft solo: the stems that are not soloed play this many dB under their fader; -60 is off (silent).</summary>
    public double SoloOthersDb { get; init; } = StemSplitter.Core.Mixer.MixerLogic.SoloOthersOff;

    /// <summary>Playback speed as a ratio (0.75 is 75 %), pitch unchanged; 1 in live mode.</summary>
    public double Speed { get; init; } = 1;

    /// <summary>Transpose in whole semitones (-6 to +6), tempo unchanged; 0 for none and in live mode.</summary>
    public int Transpose { get; init; }

    public HardwareTier Tier { get; init; } = HardwareTier.Gpu;
    public LiveSnapshot? Live { get; init; }
    public MonitorSnapshot Monitor { get; init; } = MonitorSnapshot.Off;
    public RecordingSnapshot Recording { get; init; } = RecordingSnapshot.Idle;

    /// <summary>The A/B loop, or null when none is set (always null in live mode).</summary>
    public LoopSnapshot? Loop { get; init; }

    /// <summary>The count-in, or null in live mode.</summary>
    public CountInSnapshot? CountIn { get; init; }

    /// <summary>The tempo and beat grid, or null in live mode and with no track.</summary>
    public TempoSnapshot? Tempo { get; init; }

    /// <summary>The speed trainer, or null until it is started on the open track and in live mode.</summary>
    public TrainerSnapshot? Trainer { get; init; }

    public string? Error { get; init; }

    /// <summary>The empty player.</summary>
    public static PlayerSnapshot Empty { get; } = new();
}
