using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Jobs;
using StemSplitter.Core.Library;
using StemSplitter.Core.Mixer;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Settings;
using StemSplitter.Core.Tempo;

namespace StemSplitter.Core.Player;

/// <summary>
/// The file player: the logic the web version has in <c>player.js</c> and <c>mixer-logic.js</c>, with no UI. It loads a
/// track from the library, feeds the audio engine from a feeder thread that keeps about one second queued, and reads the
/// playhead back from the audio clock less the output latency, so the position is exact in samples.
/// </summary>
/// <remarks>
/// <para><b>Feeding.</b> All stems travel in one interleaved frame, so they cannot drift apart. A chunk is read from the
/// library into one reusable buffer and copied across in blocks; nothing is allocated in the loop.</para>
/// <para><b>Buffering.</b> When the next chunk is not separated, the player asks the job manager for it at once. While
/// queued audio remains, playback carries on; once the playhead reaches the end of what was queued the engine is stopped
/// and the status is <see cref="PlayerStatus.Buffering"/>, and the player starts again by itself when the chunk arrives.
/// A seek into an unseparated region does the same.</para>
/// <para><b>Threads.</b> One lock guards the transport and mixer state. <see cref="Current"/> and
/// <see cref="ReadLevels"/> never take it, so a view model can poll them every frame while a chunk is being read.
/// <see cref="Changed"/> handlers run on the thread that made the change, never with the lock held.</para>
/// <para><b>Behavior kept from the web version</b> (<c>BACKLOG.md</c>): playback does not start by itself after a load;
/// loading a second track stops the first and leaves the second paused; <see cref="PlayerStatus.Ended"/> at the end, and
/// play after the end starts over.</para>
/// </remarks>
public sealed partial class StemPlayer : IPlayer, IDisposable
{
    private readonly StemLibrary _library;
    private readonly IJobManager _jobs;
    private readonly IAudioEngine _audio;
    private readonly SettingsStore _settings;
    private readonly ITierPolicySource _tier;
    private readonly PlayerOptions _options;
    private readonly ILogger _log;

    private readonly object _gate = new();

    // What the lock-free readers see.
    private volatile PlayerSnapshot _snapshot = PlayerSnapshot.Empty;
    private volatile LiveRun? _live;
    private long _sequence;
    private readonly object _raiseGate = new();
    private long _raised;

    // The track.
    private long _epoch;                    // bumps on every load, so a late answer for an older load is dropped
    private bool _opening;
    private TrackInfo? _info;
    private string[] _sources = [];
    private bool[] _ready = [];
    private long _numSamples;
    private int _chunkSamples;
    private int _sampleRate = 44100;
    private IDisposable? _jobSubscription;
    private string? _failure;               // fatal: the status is Error
    private string? _separationError;       // the job manager gave up on the track
    private string? _deviceError;           // the output device is lost or cannot be opened; paused, with a sentence

    // Transport.
    private bool _wantPlay;
    private bool _buffering;
    private Rest _rest = Rest.Ready;        // what a player that is not playing is: never played, paused, or at the end
    private long _pos;                      // the playhead whenever nothing is being fed

    // Feeding (valid while a run is on).
    private uint _generation;
    private long _anchor;                   // the sample that plays at clock frame 0 of this generation
    private long _fed;                      // the next sample to hand to the engine
    private int _askedChunk = -1;           // the chunk the job manager was last asked for in this run
    private int _stalledChunk = -1;         // the chunk the feeder needs and cannot read yet, or -1
    private long _underruns;
    private long _underrunsSeen;
    private long _outFed;                   // frames handed to the engine in this generation (the feed jumps back at a loop wrap)

    // Mixer.
    private MixerStem[] _stems = [];
    private double _masterDb;
    private double _soloOthersDb = MixerLogic.SoloOthersOff; // soft solo: a preference, kept by a mixer reset
    private double _speed = PlaybackSpeed.Normal;   // file mode only; live mode plays at 1
    private int _transpose = PlaybackTranspose.None; // semitones; file mode only, live mode is never transposed
    private JsonNode? _savedMixer;

    // Engine.
    private bool _engineOpen;
    private int _openStems;
    private int? _openClick;
    private string? _openDevice;

    // Reusable buffers.
    private float[] _chunk = [];
    private int _chunkIndex = -1;
    private int _chunkLength;
    private float[] _block = [];

    // Aux state later milestones fill in.
    private PlayerLive? _liveInfo;
    private PlayerMonitor _monitor = PlayerMonitor.Off;
    private PlayerRecording _recording = PlayerRecording.Idle;

    private Thread? _feeder;
    private readonly SemaphoreSlim _wake = new(0);
    private bool _stopFeeder;
    private bool _disposed;

    /// <summary>What a player that is not playing is.</summary>
    private enum Rest { Ready, Paused, Ended }

    /// <summary>
    /// The playhead of a run: enough to compute the position from the audio clock without the lock. Frame
    /// <c>FrameBase + k</c> of the generation plays source sample <c>Anchor + k</c>, wrapping over the loop when
    /// <c>Looping</c> (<see cref="LoopMath.SourceAt"/>). A count-in puts <c>LeadFrames</c> first, with <c>Beats</c> clicks
    /// <c>BeatFrames</c> apart, so frame <c>FrameBase + LeadFrames + k</c> plays source sample <c>Anchor + k</c>.
    /// </summary>
    private sealed record LiveRun(uint Generation, long Anchor, long NumSamples, int SampleRate, long FrameBase = 0, long LoopStart = 0, long LoopEnd = 0, bool Looping = false, long LeadFrames = 0, long BeatFrames = 0, int Beats = 0);

    /// <summary>
    /// Builds the player. Nothing is opened until a track is loaded and played; call <see cref="Start"/> for the feeder
    /// thread. Without a <paramref name="tempo"/> detector the count-in has only tapped tempos (and the pre-roll).
    /// </summary>
    public StemPlayer(
        StemLibrary library,
        IJobManager jobs,
        IAudioEngine audio,
        SettingsStore settings,
        ITierPolicySource tier,
        PlayerOptions? options = null,
        ILogger<StemPlayer>? logger = null,
        ITempoDetector? tempo = null)
    {
        _library = library;
        _jobs = jobs;
        _audio = audio;
        _settings = settings;
        _tier = tier;
        _options = options ?? new PlayerOptions();
        _log = logger ?? NullLogger<StemPlayer>.Instance;
        _tempo = tempo;

        LoadCountInSettings();
        _savedMixer = settings.SavedMixer;
        _masterDb = MixerLogic.RestoreMix(_savedMixer, []).MasterDb;
        _soloOthersDb = settings.SoloOthersDb;
        InitMonitor();
        _snapshot = BuildSnapshot();

        _audio.StatusChanged += OnEngineStatus;
        _tier.Changed += OnTierChanged;
    }

    // ------------------------------------------------------------------------------------------ state

    /// <inheritdoc />
    public PlayerSnapshot Current
    {
        get
        {
            var snapshot = _snapshot;
            long underruns = Volatile.Read(ref _underruns);
            if (snapshot.Underruns != underruns) snapshot = snapshot with { Underruns = underruns };
            var live = _live;
            var feed = _liveFeed;
            if (feed is not null)
            {
                // Live mode: the captured seconds and the seekable length move all the time, like the position.
                long at = live is null ? snapshot.PositionSamples : Math.Max(0, LivePosition(live));
                return snapshot with
                {
                    PositionSamples = at,
                    Position = (double)at / feed.SampleRate,
                    Duration = LiveDuration(feed),
                    Live = LiveInfo(feed, snapshot.Live?.AtLiveEdge ?? true),
                };
            }
            if (live is null) return WithCountInBeat(snapshot, 0);
            long pos = LivePosition(live);
            snapshot = WithCountInBeat(snapshot, CountInBeatOf(live));
            return pos == snapshot.PositionSamples ? snapshot : snapshot with { PositionSamples = pos, Position = (double)pos / live.SampleRate };
        }
    }

    /// <inheritdoc />
    public event Action<PlayerSnapshot>? Changed;

    /// <inheritdoc />
    public void ReadLevels(Span<float> stemPeaks, out float monitorPeak, out float masterPeak) =>
        _audio.ReadLevels(stemPeaks, out monitorPeak, out masterPeak);

    /// <summary>How many times the audio device ran dry while playing since this player started (also in the snapshot).</summary>
    public long Underruns => Volatile.Read(ref _underruns);

    /// <summary>
    /// The playhead from the audio clock: the anchor plus the frames played, less what the time stretcher holds and the
    /// output latency (in source frames at the current speed), never before the anchor.
    /// </summary>
    private long LivePosition(LiveRun live)
    {
        var clock = _audio.Clock;
        if (clock.Generation != live.Generation) return _snapshot.PositionSamples;
        long consumed = PlaybackSpeed.Heard(0, clock, live.SampleRate) - live.FrameBase - live.LeadFrames;
        if (!live.Looping) return Math.Clamp(live.Anchor + consumed, live.Anchor, live.NumSamples);
        return Math.Clamp(LoopMath.SourceAt(live.Anchor, consumed, live.LoopStart, live.LoopEnd, engaged: true), 0, live.NumSamples);
    }

    /// <summary>The seekable length of a live session: up to the live edge.</summary>
    private static double LiveDuration(ILiveFeed feed) => Math.Max(0, (double)feed.LiveEdge / feed.SampleRate);

    /// <summary>Where the playhead is now. Lock held.</summary>
    private long PositionLocked() => _live is { } live ? LivePosition(live) : _pos;

    private PlayerStatus StatusLocked()
    {
        if (_failure is not null) return PlayerStatus.Error;
        if (_liveFeed is not null) return _wantPlay ? PlayerStatus.Playing : PlayerStatus.Paused;
        if (_opening) return PlayerStatus.Loading;
        if (_info is null) return PlayerStatus.Empty;
        var policy = _tier.Current;
        if (!policy.PlayWhileSplitting && !IsComplete) return PlayerStatus.Splitting;
        if (_wantPlay) return _buffering ? PlayerStatus.Buffering : PlayerStatus.Playing;
        return _rest switch
        {
            Rest.Ended => PlayerStatus.Ended,
            Rest.Paused => PlayerStatus.Paused,
            _ => _ready.Length > 0 && _ready[0] ? PlayerStatus.Ready : PlayerStatus.Loading,
        };
    }

    private bool IsComplete => _ready.Length > 0 && Array.TrueForAll(_ready, r => r);

    private PlayerSnapshot BuildSnapshot()
    {
        var status = StatusLocked();
        var policy = _tier.Current;
        PlayerTrack? track = null;
        if (_info is { } info)
        {
            track = new PlayerTrack(
                info.Id, info.Title, info.Model, _sources, info.SampleRate, info.NumSamples, info.Duration,
                info.ChunkSamples, info.NumChunks, _ready.ToArray(), IsComplete, info.Kind, TryLastUsed(info.Id), info.Channels);
        }
        long pos = PositionLocked();
        var feed = _liveFeed;
        if (feed is not null) pos = Math.Max(0, pos);
        return new PlayerSnapshot
        {
            Mode = _liveInfo is null && feed is null ? PlayerMode.File : PlayerMode.Live,
            Status = status,
            Position = _sampleRate > 0 ? (double)pos / _sampleRate : 0,
            PositionSamples = pos,
            Duration = feed is not null ? LiveDuration(feed) : _info?.Duration ?? 0,
            Track = track,
            ChunksReady = track?.ChunksReady ?? [],
            Stems = _stems.Select(s => new PlayerStem(s.Name, s.GainDb, s.Mute, s.Solo)).ToArray(),
            MasterDb = _masterDb,
            SoloOthersDb = _soloOthersDb,
            Speed = _speed,
            Transpose = _transpose,
            Tier = policy.Tier ?? HardwareTier.Cpu,
            Live = feed is not null ? LiveInfo(feed, _liveAtEdge) : _liveInfo,
            Loop = LoopInfoLocked(),
            CountIn = CountInInfoLocked(),
            Tempo = TempoInfoLocked(),
            Trainer = TrainerInfoLocked(),
            Monitor = _monitor,
            Recording = _recording,
            Error = _failure ?? _deviceError,
            Underruns = _underruns,
        };
    }

    private DateTimeOffset? TryLastUsed(string id)
    {
        try { return _library.LastUsed(id); }
        catch (Exception ex) when (ex is TrackNotFoundException or IOException) { return null; }
    }

    /// <summary>Builds and stores the new snapshot. Lock held. Pass the result to <see cref="Raise"/> after releasing it.</summary>
    private (PlayerSnapshot Snapshot, long Sequence) PublishLocked()
    {
        var snapshot = BuildSnapshot();
        _snapshot = snapshot;
        return (snapshot, ++_sequence);
    }

    private void Raise((PlayerSnapshot Snapshot, long Sequence) published)
    {
        // Snapshots published on different threads reach the handlers in order, and a stale one is dropped.
        lock (_raiseGate)
        {
            if (published.Sequence <= _raised) return;
            _raised = published.Sequence;
            try { Changed?.Invoke(published.Snapshot); }
            catch (Exception ex) { _log.LogError(ex, "a player change handler failed"); }
        }
    }

    // ----------------------------------------------------------------------------------- later milestones

    /// <summary>
    /// Sets a live block to show in the snapshot without a feed (a placeholder for heads built before live sessions);
    /// <see cref="EnterLive"/> is the real thing and its block wins. Null returns to file mode.
    /// </summary>
    public void SetLive(PlayerLive? live) => Update(() =>
    {
        _liveInfo = live;
        if (live is not null) ResetTrainerLocked();
    });

    /// <summary>Sets the input monitor shown in the snapshot (M18).</summary>
    public void SetMonitor(PlayerMonitor monitor) => Update(() => _monitor = monitor);

    /// <summary>Sets the recording shown in the snapshot (M18).</summary>
    public void SetRecording(PlayerRecording recording) => Update(() => _recording = recording);

    private void Update(Action change)
    {
        (PlayerSnapshot, long) published;
        lock (_gate)
        {
            change();
            published = PublishLocked();
        }
        Raise(published);
    }

    private void OnTierChanged(TierPolicy policy)
    {
        (PlayerSnapshot, long) published;
        lock (_gate) published = PublishLocked();
        Raise(published);
        Wake();
    }
}
