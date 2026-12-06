using StemSplitter.Core.Hardware;
using StemSplitter.Core.Library;

namespace StemSplitter.Core.Player;

// The player state as the plan's Player State and Mixer Rules describe it. Names and shapes match
// StemSplitter.ViewModels.State.PlayerSnapshot field for field, so the App head maps one onto the other in one place
// (Hosting and Core never reference the view models).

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

    /// <summary>A track is opening, or on the GPU tier its first chunk is still separating.</summary>
    Loading,

    /// <summary>CPU tier: the whole track separates before it can play; <see cref="PlayerSnapshot.ChunksReady"/> is the progress.</summary>
    Splitting,

    /// <summary>Loaded, never played, and its first chunk is ready.</summary>
    Ready,

    /// <summary>Playing.</summary>
    Playing,

    /// <summary>Paused.</summary>
    Paused,

    /// <summary>Waiting for the chunk under the playhead to separate; plays again by itself when it arrives.</summary>
    Buffering,

    /// <summary>Played to the end. Play starts again from the top.</summary>
    Ended,

    /// <summary>Stopped by an error; <see cref="PlayerSnapshot.Error"/> says why.</summary>
    Error,
}

/// <summary>A track as the snapshot carries it: the web contract's <c>TrackInfo</c> plus the library's <c>kind</c> and last-used time.</summary>
/// <param name="Id">The library track id.</param>
/// <param name="Title">Display title.</param>
/// <param name="Model">Model id.</param>
/// <param name="Sources">Stem names in order.</param>
/// <param name="SampleRate">44100.</param>
/// <param name="NumSamples">Samples per channel.</param>
/// <param name="Duration">Seconds.</param>
/// <param name="ChunkSamples">Samples per chunk.</param>
/// <param name="NumChunks">Number of chunks.</param>
/// <param name="ChunksReady">Which chunks are separated, as of this snapshot.</param>
/// <param name="Complete">True when every chunk is separated.</param>
/// <param name="Kind">A file, or a kept live capture.</param>
/// <param name="Used">When the track was last used (UTC), or null when unknown.</param>
/// <param name="Channels">Channels of the stems (2).</param>
public sealed record PlayerTrack(
    string Id,
    string Title,
    string Model,
    IReadOnlyList<string> Sources,
    int SampleRate,
    long NumSamples,
    double Duration,
    int ChunkSamples,
    int NumChunks,
    IReadOnlyList<bool> ChunksReady,
    bool Complete,
    TrackKind Kind,
    DateTimeOffset? Used,
    int Channels = 2);

/// <summary>One stem's mixer settings.</summary>
public sealed record PlayerStem(string Name, double GainDb, bool Mute, bool Solo);

/// <summary>The live session; null in the snapshot in file mode.</summary>
/// <param name="Source">What is captured, by its display name.</param>
/// <param name="DelaySeconds">The session's fixed delay.</param>
/// <param name="KeepingStems">True when the session's stems are being written to the library.</param>
/// <param name="SecondsCaptured">Seconds captured since the session started (moves without a change event, like the position).</param>
/// <param name="AtLiveEdge">True while playback follows the live edge; false while replaying earlier audio of a kept session.</param>
/// <param name="LateWindows">Model windows that were not separated in time (played as silence where late).</param>
/// <param name="Notice">The latest thing the capture reported (the device changed, the source quit, only silence is arriving), as a sentence; null when nothing has been.</param>
/// <param name="NoticeKind">What <paramref name="Notice"/> is about.</param>
public sealed record PlayerLive(
    string Source,
    double DelaySeconds,
    bool KeepingStems,
    double SecondsCaptured = 0,
    bool AtLiveEdge = true,
    long LateWindows = 0,
    string? Notice = null,
    Platform.CaptureEventKind? NoticeKind = null);

/// <summary>Input monitoring.</summary>
public sealed record PlayerMonitor(string? Device, bool On, double GainDb)
{
    /// <summary>No device chosen, monitoring off, unity gain.</summary>
    public static PlayerMonitor Off { get; } = new(null, false, 0);
}

/// <summary>Recording of the output mix.</summary>
/// <param name="Active">True while recording.</param>
/// <param name="Path">The file being written, or the last one written once stopped.</param>
/// <param name="Seconds">Elapsed seconds of the current (or last) recording.</param>
/// <param name="Error">Why a recording stopped by itself, or null.</param>
public sealed record PlayerRecording(bool Active, string? Path, double Seconds, string? Error = null)
{
    /// <summary>Not recording and nothing recorded.</summary>
    public static PlayerRecording Idle { get; } = new(false, null, 0);
}

/// <summary>The whole player state. <see cref="IPlayer.Current"/> returns the latest one; its position moves while playing.</summary>
public sealed record PlayerSnapshot
{
    /// <summary>File or live.</summary>
    public PlayerMode Mode { get; init; } = PlayerMode.File;

    /// <summary>What the player is doing.</summary>
    public PlayerStatus Status { get; init; } = PlayerStatus.Empty;

    /// <summary>The playhead in seconds (the audio clock less the output latency while playing).</summary>
    public double Position { get; init; }

    /// <summary>The playhead as a whole sample position, exact.</summary>
    public long PositionSamples { get; init; }

    /// <summary>Track length in seconds.</summary>
    public double Duration { get; init; }

    /// <summary>The open track, or null.</summary>
    public PlayerTrack? Track { get; init; }

    /// <summary>Which chunks of the track are separated.</summary>
    public IReadOnlyList<bool> ChunksReady { get; init; } = [];

    /// <summary>One entry per stem, in track order.</summary>
    public IReadOnlyList<PlayerStem> Stems { get; init; } = [];

    /// <summary>The master fader in dB.</summary>
    public double MasterDb { get; init; }

    /// <summary>Soft solo: the stems that are not soloed play this many dB under their fader; -60 is off (silent).</summary>
    public double SoloOthersDb { get; init; } = Mixer.MixerLogic.SoloOthersOff;

    /// <summary>
    /// Playback speed as a ratio (0.75 is 75 %), pitch unchanged: <see cref="PlaybackSpeed.Min"/> to
    /// <see cref="PlaybackSpeed.Max"/> in steps of <see cref="PlaybackSpeed.Step"/>. Always 1 in live mode. Position,
    /// duration and chunks stay in seconds of the track.
    /// </summary>
    public double Speed { get; init; } = PlaybackSpeed.Normal;

    /// <summary>
    /// Transpose in whole semitones, tempo unchanged: <see cref="PlaybackTranspose.Min"/> to
    /// <see cref="PlaybackTranspose.Max"/>, 0 for none. Always 0 in live mode.
    /// </summary>
    public int Transpose { get; init; }

    /// <summary>The hardware tier (the CPU tier until the machine has been measured).</summary>
    public HardwareTier Tier { get; init; } = HardwareTier.Cpu;

    /// <summary>The live session, or null.</summary>
    public PlayerLive? Live { get; init; }

    /// <summary>Input monitoring.</summary>
    public PlayerMonitor Monitor { get; init; } = PlayerMonitor.Off;

    /// <summary>Recording of the output mix.</summary>
    public PlayerRecording Recording { get; init; } = PlayerRecording.Idle;

    /// <summary>The A/B loop of the open track, or null when none is set (always null in live mode).</summary>
    public PlayerLoop? Loop { get; init; }

    /// <summary>The count-in settings and the beat sounding; null in live mode. Its <see cref="PlayerCountIn.Beat"/> moves without a change event.</summary>
    public PlayerCountIn? CountIn { get; init; }

    /// <summary>The tempo and beat grid of the open track; null in live mode and with no track. <c>tempo.grid</c> has the beats.</summary>
    public PlayerTempo? Tempo { get; init; }

    /// <summary>
    /// The speed trainer; null until it is started on the open track, and in live mode. Its pass and passes left move
    /// without a change event, like the position; a step changes the speed and is announced.
    /// </summary>
    public PlayerTrainer? Trainer { get; init; }

    /// <summary>
    /// A sentence for the user: why the player is in <see cref="PlayerStatus.Error"/>, or, while paused, why it cannot play
    /// (the audio device went away: choose another).
    /// </summary>
    public string? Error { get; init; }

    /// <summary>
    /// How many times the audio device ran out of audio while playing since the player started (dropouts). Moves
    /// without a change event, like the position, so a reader that polls sees it.
    /// </summary>
    public long Underruns { get; init; }

    /// <summary>The empty player.</summary>
    public static PlayerSnapshot Empty { get; } = new();
}
