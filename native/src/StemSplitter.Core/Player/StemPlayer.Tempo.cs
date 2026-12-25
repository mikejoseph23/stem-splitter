using Microsoft.Extensions.Logging;
using StemSplitter.Core.Localization;
using StemSplitter.Core.Tempo;

namespace StemSplitter.Core.Player;

public sealed partial class StemPlayer
{
    // The tempo and beat grid. The detector (ITempoDetector, off this thread) reports the detected grid as chunks are
    // separated; the user's correction for the track (TrackTempo, kept in the settings file) is applied on top of it,
    // and the result is the grid in effect (TempoGrid): what the count-in clicks on, what tempo.grid returns, and what
    // loops will snap to. It is rebuilt whenever either changes, and the snapshot's tempo.revision moves when its beats,
    // bars or trusted stretches do. A manual tempo gets a phase (an anchor), so it builds a steady grid of its own; one
    // saved by 2.0 has none until it is next corrected, and sets only how fast the clicks are, as it did then.

    /// <summary>Why the tempo and beat grid are not available in live mode (the view models show it).</summary>
    public static string TempoNotLive => CoreText.Get("Player.TempoNotLive");

    // The open track's detection: the session that runs it and the latest grid it reported.
    private readonly ITempoDetector? _tempo;
    private ITempoSession? _tempoSession;
    private BeatGrid? _grid;

    // The open track's correction and the grid in effect (rebuilt from _grid and _correction; never null).
    private TrackTempo _correction = TrackTempo.None;
    private TempoGrid _effective = TempoGrid.None(44100);
    private long _tempoRevision;
    private int _tempoPruned;

    /// <summary>The detected grid of the open track (null until the first analysis), for diagnostics and tests.</summary>
    public BeatGrid? DetectedGrid
    {
        get { lock (_gate) return _grid; }
    }

    /// <summary>The grid in effect for the open track (an empty grid with none), for diagnostics and tests.</summary>
    public TempoGrid GridInEffect
    {
        get { lock (_gate) return _effective; }
    }

    /// <summary>The open track's saved correction. Lock held.</summary>
    private void LoadTrackTempoLocked(string trackId)
    {
        _correction = _settings.TrackTempoOf(trackId);
        RebuildGridLocked();
    }

    /// <summary>Starts detecting the open track's beat grid. Lock held.</summary>
    private void StartTempoLocked(Library.TrackInfo info)
    {
        _grid = null;
        RebuildGridLocked();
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

    /// <summary>Stops the open track's detection and forgets its correction (the track is closing). Lock held.</summary>
    private void StopTempoLocked()
    {
        _tempoSession?.Dispose();
        _tempoSession = null;
        _grid = null;
        _correction = TrackTempo.None;
        RebuildGridLocked();
    }

    /// <summary>Tells the detection which chunks are separated now. Lock held.</summary>
    private void TempoChunksLocked() => _tempoSession?.ChunksReady(_ready);

    /// <summary>A new grid from the detector (on its thread): the grid in effect is rebuilt, and shown when it changes what the snapshot says.</summary>
    private void OnGrid(long epoch, BeatGrid grid)
    {
        (PlayerSnapshot, long)? published = null;
        lock (_gate)
        {
            if (_disposed || epoch != _epoch || _info is null) return;
            var before = (CountInInfoLocked(), TempoInfoLocked(), LoopInfoLocked());
            _grid = grid;
            RebuildGridLocked();
            if ((CountInInfoLocked(), TempoInfoLocked(), LoopInfoLocked()) != before) published = PublishLocked();
        }
        if (published is { } p) Raise(p);
    }

    /// <summary>Rebuilds the grid in effect; moves the revision when its beats, bars or trusted stretches changed. Lock held.</summary>
    private void RebuildGridLocked()
    {
        var next = _info is null ? TempoGrid.None(_sampleRate) : _correction.Apply(_grid, _numSamples, _sampleRate);
        if (!next.SameAs(_effective)) _tempoRevision++;
        _effective = next;
    }

    /// <summary>
    /// Makes <paramref name="next"/> the open track's correction and saves it. The track's saved loop, which
    /// <paramref name="next"/> carries, stays saved as it is (a loop is never moved by a correction). Lock held, a track open.
    /// </summary>
    private void ApplyCorrectionLocked(TrackTempo next)
    {
        _correction = next;
        if (next.IsCorrected) _settings.SetTrackTempo(_info!.Id, next);
        else _settings.RemoveTrackTempo(_info!.Id);
        RebuildGridLocked();
    }

    /// <summary>
    /// Corrects the open track's tempo and grid (see <see cref="TempoChange"/>): a manual tempo, half or double, a nudge,
    /// where a bar starts, beats per bar. Kept for the track in the settings file. A count-in already running is not changed.
    /// </summary>
    /// <exception cref="PlayerRefusedException">Live mode, no track, nothing given, a value out of range, or a bar start with no beats to put it on.</exception>
    public void SetTempo(TempoChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        (PlayerSnapshot, long) published;
        lock (_gate)
        {
            ThrowIfDisposed();
            RequireTempoTrackLocked();
            if (change.IsEmpty) throw new PlayerRefusedException(CoreText.Get("Player.TempoNeedsChange"));
            if (change.Bpm is { } t && !CountInMath.IsValidBpm(t)) throw BpmRange();
            if (change.Factor is { } f && !TrackTempo.IsValidFactor(f)) throw new PlayerRefusedException(CoreText.Get("Player.TempoFactor"));
            if (change.BeatsPerBar is { } n && !TrackTempo.IsValidBeatsPerBar(n))
                throw new PlayerRefusedException(CoreText.Format("Player.BeatsPerBarRange", TrackTempo.MinBeatsPerBar, TrackTempo.MaxBeatsPerBar));
            if (change.NudgeMs is { } ms && !double.IsFinite(ms)) throw new PlayerRefusedException(CoreText.Get("Player.TempoNeedsChange"));
            if (change.BarStartSeconds is { } bs && !double.IsFinite(bs)) throw new PlayerRefusedException(CoreText.Get("Player.TempoNeedsChange"));

            var next = _correction;
            if (change.Bpm is { } bpm)
            {
                bpm = Math.Round(bpm, 1);
                next = next with { Bpm = bpm, Factor = 1, AnchorSeconds = AnchorLocked(bpm, change.AnchorSeconds, next.AnchorSeconds) };
            }
            else if (next is { Bpm: { } saved, AnchorSeconds: null })
            {
                // A tempo saved by 2.0 has no phase: it gets one with its first correction.
                next = next with { AnchorSeconds = AnchorLocked(saved, null, null) };
            }
            if (change.Factor is { } factor) next = next with { Factor = factor };
            double baseBpm = next.Bpm ?? _grid?.Bpm ?? 0;
            if (baseBpm > 0 && !CountInMath.IsValidBpm(Math.Round(baseBpm * next.Factor, 1))) throw BpmRange();
            if (change.BeatsPerBar is { } beats) next = next with { BeatsPerBar = beats };
            if (change.NudgeMs is { } nudge)
            {
                double bpmInEffect = baseBpm * next.Factor;
                next = next with { NudgeMs = TrackTempo.ClampNudge(nudge, bpmInEffect > 0 ? 60.0 * _sampleRate / bpmInEffect : 0, _sampleRate) };
            }
            if (change.BarStartHere || change.BarStartSeconds is not null)
            {
                // On a halved grid the beat may be one that halving left out: the half kept then follows it.
                double at = change.BarStartHere ? PositionLocked() : change.BarStartSeconds!.Value * _sampleRate;
                var grid = (next with { BarStartSeconds = null, Factor = next.Factor == 0.5 ? 1 : next.Factor }).Apply(_grid, _numSamples, _sampleRate);
                int beat = grid.NearestBeat(at);
                if (beat < 0) throw new PlayerRefusedException(CoreText.Get("Player.TempoNoGrid"));
                next = next with { BarStartSeconds = Math.Round(grid.Beats[beat] / _sampleRate, 5) };
            }
            ApplyCorrectionLocked(next);
            published = PublishLocked();
        }
        Raise(published);

        static PlayerRefusedException BpmRange() =>
            new(CoreText.Format("Player.CountInBpmRange", (int)CountInMath.MinBpm, (int)CountInMath.MaxBpm));
    }

    /// <summary>
    /// Where a manual tempo of <paramref name="bpm"/> has a beat, in seconds: the heard position of the taps (or a trusted
    /// detected beat within 15 % of a beat of it), else the anchor it had, else the trusted detected beat nearest the
    /// playhead, else the playhead. Lock held.
    /// </summary>
    private double AnchorLocked(double bpm, double? heardSeconds, double? existing)
    {
        double period = 60.0 * _sampleRate / bpm;
        double at;
        if (heardSeconds is { } h && double.IsFinite(h))
        {
            double s = Math.Clamp(h, 0, Math.Max(0, (double)_numSamples / _sampleRate)) * _sampleRate;
            at = TrackTempo.TrustedBeatNear(_grid, s, 0.15 * period) ?? s;
        }
        else if (existing is { } e) return e;
        else
        {
            double pos = PositionLocked();
            at = TrackTempo.TrustedBeatNear(_grid, pos) ?? pos;
        }
        return Math.Round(at / _sampleRate, 5);
    }

    /// <summary>
    /// Forgets every correction of the open track's tempo and grid (a manual tempo, half or double, the nudge, the bar
    /// start, beats per bar), so the grid and the count-in go back to the detected ones (or to the pre-roll when nothing
    /// was detected).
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
            ApplyCorrectionLocked(TrackTempo.None with { Loop = _correction.Loop });
            published = PublishLocked();
        }
        Raise(published);
    }

    /// <summary>The open track's tempo block and the grid in effect behind it.</summary>
    /// <exception cref="PlayerRefusedException">Live mode, or no track is open.</exception>
    public PlayerTempoGrid ReadTempoGrid()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            RequireTempoTrackLocked();
            return new PlayerTempoGrid(TempoInfoLocked()!, _effective);
        }
    }

    /// <summary>Refuses unless a track (not a live session) is open. Lock held.</summary>
    private void RequireTempoTrackLocked()
    {
        if (_liveFeed is not null || _liveInfo is not null) throw new PlayerRefusedException(CoreText.Get("Player.TempoNotLive"));
        if (_failure is not null) throw new PlayerRefusedException(_failure);
        if (_info is null) throw new PlayerRefusedException(CoreText.Get(_opening ? "Player.StillOpening" : "Player.OpenTrackFirst"));
    }

    /// <summary>Where the tempo comes from now: none without a usable tempo, tapped when the user corrected anything, else detected. Lock held.</summary>
    private TempoSource TempoSourceLocked() =>
        _info is null || !_effective.HasTempo ? TempoSource.None
        : _correction.IsCorrected ? TempoSource.Tapped
        : TempoSource.Detected;

    /// <summary>The tempo block of the snapshot; null in live mode and with no track. Lock held.</summary>
    private PlayerTempo? TempoInfoLocked()
    {
        if (_liveFeed is not null || _liveInfo is not null || _info is null) return null;
        var g = _effective;
        var source = TempoSourceLocked();
        TempoOrigin? from = g.DetectedFrom switch
        {
            BeatSource.Drums => TempoOrigin.Drums,
            BeatSource.Mix => TempoOrigin.Others,
            _ => null,
        };
        double? barStart = g.BarStartIndex >= 0 ? Math.Round(g.Beats[g.BarStartIndex] / g.SampleRate, 4) : null;
        double confidence = _grid is { } d ? Math.Round(d.Confidence, 2) : 0;
        return new PlayerTempo(source == TempoSource.None ? null : Math.Round(g.Bpm, 1), source, from, confidence, g.BeatsPerBar, barStart, g.NudgeMs, _tempoRevision,
            PlayerTempo.FactorOf(_correction.Factor));
    }

    /// <summary>
    /// Once per start, on a pool thread: drops the tempo entries of tracks no longer in the library (deleted or evicted,
    /// perhaps by the other version). Skipped when the library is empty (a moved or unmounted cache folder).
    /// </summary>
    private void PruneTrackTemposOnce()
    {
        if (Interlocked.Exchange(ref _tempoPruned, 1) != 0) return;
        _ = Task.Run(PruneTrackTempos);
    }

    /// <summary>Drops the tempo entries of tracks no longer in the library, now. Returns how many went (tests).</summary>
    public int PruneTrackTempos()
    {
        try
        {
            var ids = _settings.TrackTempoIds();
            if (ids.Count == 0 || _library.List().Count == 0) return 0;
            // A song that is still to be moved here is not gone. Asked first: a song on its way is always in one of the two.
            var gone = ids.Where(id => !_library.IsElsewhere(id) && !_library.Has(id)).ToHashSet(StringComparer.Ordinal);
            if (gone.Count == 0) return 0;
            int removed;
            lock (_gate)
            {
                if (_disposed) return 0;
                removed = _settings.PruneTrackTempos(id => !gone.Contains(id) || id == _info?.Id);
            }
            _log.LogInformation("dropped the saved tempo of {Count} tracks no longer in the library", removed);
            return removed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException or Hardware.SettingsFileException)
        {
            _log.LogWarning(ex, "could not prune saved tempos");
            return 0;
        }
    }
}
