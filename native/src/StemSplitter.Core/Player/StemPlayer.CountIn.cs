using Microsoft.Extensions.Logging;
using StemSplitter.Core.Localization;
using StemSplitter.Core.Tempo;

namespace StemSplitter.Core.Player;

public sealed partial class StemPlayer
{
    // The count-in. Pressing play (when it is on) queues <beats> beats of clicks ahead of the music in the same stream the
    // engine plays, so the music starts on the beat after the last click to the sample, whatever the device's latency, and
    // the clicks keep time with the song at any speed (a beat is the song's beat in stream frames). The clicks travel on
    // one extra engine channel after the stems (a "click stem"): the mixer carries them to the master, nothing is added to
    // the stems or the library, and no stem fader, mute or solo moves them. Live mode has no click channel and no count-in.
    // Only an explicit play counts in: a seek, a loop wrap, a resume after a stall and a loop change do not.
    //
    // The tempo and the beat grid are detected from the separated drums (ITempoDetector, off this thread, refined as more
    // chunks arrive), so the clicks land on the song's own beat. A tempo tapped or typed for the track overrides the
    // detected one until it is cleared. With no tempo (no drums, rubato, a passage without a steady beat) a count-in play
    // starts a couple of seconds early instead, with no clicks: the pre-roll.

    /// <summary>Why the count-in is not available in live mode (the view models show it).</summary>
    public static string CountInNotLive => CoreText.Get("Player.CountInNotLive");

    /// <summary>The click's level on the engine's click channel (before the master fader).</summary>
    public const float ClickGain = 0.7f;

    private bool _ciOn;
    private int _ciBeats = CountInMath.DefaultBeats;
    private double _ciDefaultBpm = CountInMath.DefaultBpm;     // shown when there is no track (or nothing detected)
    private double? _ciTapped;                                 // the open track's tapped or typed tempo, or null
    private bool _ciFromLoopStart = true;

    // The open track's detection: the session that runs it and the latest grid it reported.
    private readonly ITempoDetector? _tempo;
    private ITempoSession? _tempoSession;
    private BeatGrid? _grid;

    // The count-in of the current run (zero when it has none).
    private long _leadFrames;
    private long _leadFed;
    private long _beatFrames;
    private int _leadBeats;

    /// <summary>Stems the engine is opened with: the track's (one silent stem with none), plus the click channel in file mode.</summary>
    private int EngineStems => Math.Max(1, _sources.Length) + (_liveFeed is null && _sources.Length > 0 ? 1 : 0);

    /// <summary>Floats per engine frame.</summary>
    private int EngineWidth => EngineStems * 2;

    /// <summary>The click channel's index among the engine's stems, or null when the engine has none (live mode, no track).</summary>
    private int? ClickStem => _liveFeed is null && _sources.Length > 0 ? _sources.Length : null;

    /// <summary>
    /// The speed changed. The clicks already queued were written for the old speed (a beat spans <c>speed</c> times its
    /// output frames in the stream), so a run still counting in starts again at the new speed, from the same point of the
    /// count. Lock held.
    /// </summary>
    private void RecountLocked(double before)
    {
        if (!_wantPlay || _buffering || _live is not { LeadFrames: > 0 } run || _liveFeed is not null) return;
        var clock = _audio.Clock;
        if (clock.Generation != run.Generation) return;
        long elapsed = PlaybackSpeed.Heard(0, clock, run.SampleRate) - run.FrameBase;
        if (elapsed < 0 || elapsed >= run.LeadFrames) return;
        _live = null;
        // The beats are stream frames, the same at any speed: only the ticks still queued are written again.
        BeginRunLocked(countIn: true, leadSkip: elapsed);
    }

    private void LoadCountInSettings()
    {
        _ciOn = _settings.CountInOn;
        _ciBeats = _settings.CountInBeats;
        _ciDefaultBpm = _settings.CountInBpm;
        _ciFromLoopStart = _settings.CountInFromLoopStart;
    }

    /// <summary>The open track's tapped tempo, if it has one. Lock held.</summary>
    private void LoadTrackTempoLocked(string trackId) => _ciTapped = _settings.TrackTempo(trackId);

    /// <summary>Starts detecting the open track's beat grid. Lock held.</summary>
    private void StartTempoLocked(Library.TrackInfo info)
    {
        _grid = null;
        if (_tempo is null) return;
        long epoch = _epoch;
        try
        {
            _tempoSession = _tempo.Open(info, grid => OnGrid(epoch, grid));
            _tempoSession.ChunksReady(_ready);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "could not start tempo detection for {Track}", info.Id);
            _tempoSession = null;
        }
    }

    /// <summary>Stops the open track's detection. Lock held.</summary>
    private void StopTempoLocked()
    {
        _tempoSession?.Dispose();
        _tempoSession = null;
        _grid = null;
    }

    /// <summary>Tells the detection which chunks are separated now. Lock held.</summary>
    private void TempoChunksLocked() => _tempoSession?.ChunksReady(_ready);

    /// <summary>A new grid from the detector (on its thread): kept for the next count-in, and shown when it changes what the snapshot says.</summary>
    private void OnGrid(long epoch, BeatGrid grid)
    {
        (PlayerSnapshot, long)? published = null;
        lock (_gate)
        {
            if (_disposed || epoch != _epoch || _info is null) return;
            var before = CountInInfoLocked();
            _grid = grid;
            if (CountInInfoLocked() != before) published = PublishLocked();
        }
        if (published is { } p) Raise(p);
    }

    /// <summary>The detected grid of the open track (null until the first analysis), for diagnostics and tests.</summary>
    public BeatGrid? DetectedGrid
    {
        get { lock (_gate) return _grid; }
    }

    /// <summary>
    /// Changes the count-in; any argument may be left out. A tempo is kept for the open track (in the settings file, not the
    /// library), or as the default when none is open. A count-in already running is not changed.
    /// </summary>
    /// <exception cref="PlayerRefusedException">Live mode, a tempo outside 30 to 300, or a beat count outside 1 to 16.</exception>
    public void SetCountIn(bool? on, int? beats, double? bpm, bool? fromLoopStart)
    {
        (PlayerSnapshot, long) published;
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_liveFeed is not null || _liveInfo is not null) throw new PlayerRefusedException(CoreText.Get("Player.CountInNotLive"));
            if (beats is { } b && (b < CountInMath.MinBeats || b > CountInMath.MaxBeats))
                throw new PlayerRefusedException(CoreText.Format("Player.CountInBeatsRange", CountInMath.MinBeats, CountInMath.MaxBeats));
            if (bpm is { } t && !CountInMath.IsValidBpm(t))
                throw new PlayerRefusedException(CoreText.Format("Player.CountInBpmRange", (int)CountInMath.MinBpm, (int)CountInMath.MaxBpm));

            if (on is { } o) _settings.CountInOn = _ciOn = o;
            if (beats is { } nb) _settings.CountInBeats = _ciBeats = nb;
            if (fromLoopStart is { } f) _settings.CountInFromLoopStart = _ciFromLoopStart = f;
            if (bpm is { } nt)
            {
                nt = Math.Round(nt, 1);
                if (_info is { } info)
                {
                    _ciTapped = nt;
                    _settings.SetTrackTempo(info.Id, nt);
                }
                else _settings.CountInBpm = _ciDefaultBpm = nt;
            }
            published = PublishLocked();
        }
        Raise(published);
    }

    /// <summary>
    /// Forgets the open track's tapped or typed tempo, so the count-in goes back to the detected one (or to the pre-roll
    /// when nothing was detected).
    /// </summary>
    /// <exception cref="PlayerRefusedException">Live mode, or no track is open.</exception>
    public void ClearTempo()
    {
        (PlayerSnapshot, long) published;
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_liveFeed is not null || _liveInfo is not null) throw new PlayerRefusedException(CoreText.Get("Player.CountInNotLive"));
            if (_info is null) throw new PlayerRefusedException(CoreText.Get(_opening ? "Player.StillOpening" : "Player.OpenTrackFirst"));
            _ciTapped = null;
            _settings.RemoveTrackTempo(_info.Id);
            published = PublishLocked();
        }
        Raise(published);
    }

    /// <summary>Where the tempo comes from now. Lock held.</summary>
    private TempoSource TempoSourceLocked() =>
        _info is null ? TempoSource.None
        : _ciTapped is not null ? TempoSource.Tapped
        : _grid is { IsUsable: true } ? TempoSource.Detected
        : TempoSource.None;

    /// <summary>The count-in as the snapshot shows it; null in live mode. Lock held.</summary>
    private PlayerCountIn? CountInInfoLocked()
    {
        if (_liveFeed is not null || _liveInfo is not null) return null;
        var source = TempoSourceLocked();
        double bpm = source switch
        {
            TempoSource.Tapped => _ciTapped!.Value,
            TempoSource.Detected => Math.Round(_grid!.Bpm, 1),
            _ => _ciDefaultBpm,
        };
        double? detected = _info is not null && _grid is { Bpm: > 0 } g ? Math.Round(g.Bpm, 1) : null;
        double confidence = _info is not null && _grid is { } grid ? Math.Round(grid.Confidence, 2) : 0;
        return new PlayerCountIn(_ciOn, _ciBeats, bpm, _ciFromLoopStart, CountInBeatOf(_live), source, detected, confidence);
    }

    /// <summary>The beat sounding in this run, or 0 when it is not counting in (or the clock is on another generation).</summary>
    private int CountInBeatOf(LiveRun? live)
    {
        if (live is null || live.LeadFrames <= 0) return 0;
        var clock = _audio.Clock;
        if (clock.Generation != live.Generation) return 0;
        long elapsed = PlaybackSpeed.Heard(0, clock, live.SampleRate) - live.FrameBase;
        if (elapsed >= live.LeadFrames) return 0; // the music has started (it may come in a little before the next beat)
        return CountInMath.BeatAt(elapsed, live.BeatFrames, live.Beats);
    }

    private static PlayerSnapshot WithCountInBeat(PlayerSnapshot snapshot, int beat) =>
        snapshot.CountIn is { } ci && ci.Beat != beat ? snapshot with { CountIn = ci with { Beat = beat } } : snapshot;

    /// <summary>Whether a play that starts now counts in. Lock held.</summary>
    private bool CountInWantedLocked() => _ciOn && _liveFeed is null;

    /// <summary>Where a count-in play starts: the loop's start when that option is on and the playhead is inside a loop that is on. Lock held.</summary>
    private void ApplyLoopStartLocked()
    {
        if (_ciFromLoopStart && _loopSet && _loopOn && _pos >= _loopStart && _pos <= _loopEnd) _pos = _loopStart;
    }

    /// <summary>How a count-in play from <c>_pos</c> starts: clicks on the grid, or a pre-roll. Lock held.</summary>
    private CountInPlan PlanCountInLocked() =>
        CountInMath.Plan(_pos, _ciBeats, _ciTapped, _grid, _sampleRate, _speed, SeparatedFromLocked(_pos));

    /// <summary>The first sample of the separated audio running up to <paramref name="pos"/> without a gap (pos itself when its chunk is not separated). Lock held.</summary>
    private long SeparatedFromLocked(long pos)
    {
        if (_chunkSamples <= 0 || _ready.Length == 0) return pos;
        int c = ChunkAt(Math.Min(pos, Math.Max(0, _numSamples - 1)));
        if (!_ready[c]) return pos;
        while (c > 0 && _ready[c - 1]) c--;
        return (long)c * _chunkSamples;
    }

    /// <summary>Fills the block with <paramref name="n"/> frames of click track: silent stems, the click on the extra channel. Lock held.</summary>
    private void FillClickBlock(int n, int width)
    {
        var block = _block;
        Array.Clear(block, 0, n * width);
        int click = _sources.Length * 2;
        for (int f = 0; f < n; f++)
        {
            float v = CountInMath.Click(_leadFed + f, _beatFrames, _sampleRate, _speed);
            block[f * width + click] = v;
            block[f * width + click + 1] = v;
        }
    }
}
