using StemSplitter.Core.Localization;

namespace StemSplitter.Core.Player;

public sealed partial class StemPlayer
{
    // The count-in. Pressing play (when it is on) queues <beats> beats of clicks ahead of the music in the same stream the
    // engine plays, so the music starts on the beat after the last click to the sample, whatever the device's latency, and
    // the click timing is output (wall clock) time: a playback rate never touches it. The clicks travel on one extra
    // engine channel after the stems (a "click stem"): the mixer carries them to the master, nothing is added to the stems
    // or the library, and no stem fader, mute or solo moves them. Live mode has no click channel and no count-in.
    // Only an explicit play counts in: a seek, a loop wrap, a resume after a stall and a loop change do not.

    /// <summary>Why the count-in is not available in live mode (the view models show it).</summary>
    public static string CountInNotLive => CoreText.Get("Player.CountInNotLive");

    /// <summary>The click's level on the engine's click channel (before the master fader).</summary>
    public const float ClickGain = 0.7f;

    private bool _ciOn;
    private int _ciBeats = CountInMath.DefaultBeats;
    private double _ciDefaultBpm = CountInMath.DefaultBpm;     // a track with no tempo of its own
    private double _ciBpm = CountInMath.DefaultBpm;            // the open track's tempo
    private bool _ciFromLoopStart = true;

    // The count-in of the current run (zero when it has none).
    private long _leadFrames;
    private long _leadFed;
    private long _beatFrames;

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
        BeginRunLocked(countIn: true, leadSkip: (long)Math.Round(elapsed * _speed / before));
    }

    private void LoadCountInSettings()
    {
        _ciOn = _settings.CountInOn;
        _ciBeats = _settings.CountInBeats;
        _ciDefaultBpm = _settings.CountInBpm;
        _ciBpm = _ciDefaultBpm;
        _ciFromLoopStart = _settings.CountInFromLoopStart;
    }

    /// <summary>The open track's tempo: its own, or the default. Lock held.</summary>
    private void LoadTrackTempoLocked(string trackId) => _ciBpm = _settings.TrackTempo(trackId) ?? _ciDefaultBpm;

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
                _ciBpm = nt;
                if (_info is { } info) _settings.SetTrackTempo(info.Id, nt);
                else _settings.CountInBpm = _ciDefaultBpm = nt;
            }
            published = PublishLocked();
        }
        Raise(published);
    }

    /// <summary>The count-in as the snapshot shows it; null in live mode. Lock held.</summary>
    private PlayerCountIn? CountInInfoLocked() =>
        _liveFeed is not null || _liveInfo is not null
            ? null
            : new PlayerCountIn(_ciOn, _ciBeats, _ciBpm, _ciFromLoopStart, CountInBeatOf(_live));

    /// <summary>The beat sounding in this run, or 0 when it is not counting in (or the clock is on another generation).</summary>
    private int CountInBeatOf(LiveRun? live)
    {
        if (live is null || live.LeadFrames <= 0) return 0;
        var clock = _audio.Clock;
        if (clock.Generation != live.Generation) return 0;
        long elapsed = PlaybackSpeed.Heard(0, clock, live.SampleRate) - live.FrameBase;
        return CountInMath.BeatAt(elapsed, live.BeatFrames, (int)(live.LeadFrames / live.BeatFrames));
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
