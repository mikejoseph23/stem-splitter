using System.Globalization;
using StemSplitter.Core.Localization;
using StemSplitter.Core.Mixer;
using StemSplitter.Core.Tempo;

namespace StemSplitter.Core.Player;

public sealed partial class StemPlayer
{
    // The A/B loop. The loop belongs to the open track (a load or a live session clears it) and is kept in source samples,
    // so it means the same music whatever the playback rate. A run decides once, when it starts, whether it wraps
    // (LoopMath.Engages); the feeder then goes back to the loop's start each time it reaches the end, fading a few
    // milliseconds out and in around the jump. A loop changed while playing keeps what is already queued when that audio
    // is still right, and otherwise starts the run again from the playhead, as a seek does.

    /// <summary>Why the loop is not available in live mode (the view models show it).</summary>
    public static string LoopNotLive => CoreText.Get("Player.LoopNotLive");

    private bool _loopSet;
    private bool _loopOn;
    private long _loopStart;
    private long _loopEnd;

    // The loop of the current run (fixed while it wraps; see LoopChangedLocked).
    private bool _runLooping;
    private long _runLoopStart;
    private long _runLoopEnd;
    private bool _afterWrap;            // the frames being fed follow a wrap: they fade in
    private long _lastWrapOut = -1;     // the generation frame the last wrap was fed at, or -1

    // Snapping, and the loop saved per track. Edges asked for by loop.set snap to the grid in effect (BeatSnap) before
    // LoopMath.Resolve has the last word; loop.bars, loop.shift and loop.scale work on the grid's real beats. Every
    // change of the region is saved with the track's tempo (tempo.tracks) and comes back, turned off, when the track is
    // opened again. What the edges sit on (the snapshot's snap and bars) is worked out from the grid each time, so a
    // correction of the grid never moves a loop.

    private long _closeSlack;      // how far snapping moved a newly set end back from where it was asked for (see LoopChangedLocked)
    private long _relocate = -1;   // where a loop change moves the playhead (the loop moved under it), or -1

    /// <summary>
    /// Sets the loop and turns it on. Seconds are clamped to the track. Given only a start (or an end), the other end is
    /// kept when it still makes a loop, otherwise the track's end (or start); see <see cref="LoopMath.Resolve"/>. The
    /// ends given snap to the nearest beat or bar start where the grid is trusted (<paramref name="snap"/>, or the
    /// <c>loop.snap</c> setting when null; see <see cref="BeatSnap.SnapRegion"/>).
    /// </summary>
    /// <exception cref="PlayerRefusedException">No track, live mode, neither end given, or the loop would be too short.</exception>
    public void SetLoop(double? startSeconds, double? endSeconds, LoopSnap? snap = null)
    {
        var unit = snap ?? _settings.LoopSnap;
        ChangeLoop(endMoved: endSeconds is not null, () =>
        {
            if (startSeconds is null && endSeconds is null) throw new PlayerRefusedException(CoreText.Get("Player.LoopNeedsPoint"));
            long? start = startSeconds is { } a ? MixerLogic.SecondsToSample(a, _sampleRate, _numSamples) : null;
            long? end = endSeconds is { } b ? MixerLogic.SecondsToSample(b, _sampleRate, _numSamples) : null;
            long min = MinLoopLocked();
            var asked = LoopMath.Resolve(start, end, _loopSet ? (_loopStart, _loopEnd) : null, _numSamples, min) ?? throw LoopTooShort();
            // Both given in the wrong order were swapped: snap what was given, at whichever end it landed.
            bool both = start is not null && end is not null;
            var region = BeatSnap.SnapRegion(asked.Start, asked.End, both || start is not null, both || end is not null, _effective, unit, min);
            if (region.End - region.Start < min) throw LoopTooShort();
            _closeSlack = asked.End - region.End;
            SetRegionLocked(region);
        });
    }

    /// <summary>
    /// Sets a loop of <paramref name="count"/> bars of the grid's real beats and turns it on: from the bar start at or
    /// before <paramref name="fromSeconds"/> (the playhead when null), or from the beat when the <c>loop.snap</c> setting
    /// is <c>beat</c>. See <see cref="BeatSnap.Bars"/>.
    /// </summary>
    /// <exception cref="PlayerRefusedException">No track, live mode, a count out of range, no trusted grid there, or not that many beats after it.</exception>
    public void SetLoopBars(int count, double? fromSeconds = null)
    {
        var unit = _settings.LoopSnap == LoopSnap.Beat ? LoopSnap.Beat : LoopSnap.Bar;
        ChangeLoop(endMoved: false, () =>
        {
            if (count < 1 || count > BeatSnap.MaxBars) throw new PlayerRefusedException(CoreText.Format("Player.LoopBarsRange", 1, BeatSnap.MaxBars));
            long from = fromSeconds is { } f ? MixerLogic.SecondsToSample(f, _sampleRate, _numSamples) : PositionLocked();
            var region = BeatSnap.Bars(_effective, from, count, unit, out bool noGrid)
                ?? throw new PlayerRefusedException(noGrid ? CoreText.Get("Player.LoopBarsNoGrid") : CoreText.Format("Player.LoopBarsNoRoom", count));
            if (region.End - region.Start < MinLoopLocked()) throw LoopTooShort();
            SetRegionLocked(region);
        });
    }

    /// <summary>
    /// Moves the loop back or forward (<paramref name="forward"/>) by its own length: by its bars or beats when it sits on
    /// the grid, else in seconds (see <see cref="BeatSnap.Shift"/>). A playhead inside a loop that is on moves with it.
    /// </summary>
    /// <exception cref="PlayerRefusedException">No track, live mode, or no loop is set.</exception>
    public void ShiftLoop(bool forward) => ChangeLoop(endMoved: false, () =>
    {
        if (!_loopSet) throw new PlayerRefusedException(CoreText.Get("Player.NoLoopToChange"));
        var region = BeatSnap.Shift(_loopStart, _loopEnd, _effective, forward, _numSamples);
        long pos = PositionLocked();
        if (_loopOn && pos >= _loopStart && pos < _loopEnd && region.Start != _loopStart)
            _relocate = Math.Clamp(pos + (region.Start - _loopStart), region.Start, Math.Max(region.Start, region.End - 1));
        SetRegionLocked(region, keepOn: true);
    });

    /// <summary>
    /// Halves or doubles the loop (<paramref name="doubled"/>), keeping its start; on the grid when it was on it (see
    /// <see cref="BeatSnap.Scale"/>). A playhead in a loop that is on, past the new end, goes to the same place in the loop.
    /// </summary>
    /// <exception cref="PlayerRefusedException">No track, live mode, no loop is set, or the loop would be too short.</exception>
    public void ScaleLoop(bool doubled) => ChangeLoop(endMoved: false, () =>
    {
        if (!_loopSet) throw new PlayerRefusedException(CoreText.Get("Player.NoLoopToChange"));
        var region = BeatSnap.Scale(_loopStart, _loopEnd, _effective, doubled, _numSamples);
        if (region.End - region.Start < MinLoopLocked()) throw LoopTooShort();
        long pos = PositionLocked();
        if (_loopOn && pos >= region.End && pos < _loopEnd)
            _relocate = region.Start + (pos - region.Start) % (region.End - region.Start);
        SetRegionLocked(region, keepOn: true);
    });

    /// <summary>Makes <paramref name="region"/> the loop: turned on, or left as it was with <paramref name="keepOn"/>. Lock held.</summary>
    private void SetRegionLocked((long Start, long End) region, bool keepOn = false)
    {
        (_loopStart, _loopEnd) = region;
        _loopSet = true;
        if (!keepOn) _loopOn = true;
    }

    /// <summary>The shortest loop, in samples. Lock held.</summary>
    private long MinLoopLocked() => Math.Max(1, (long)Math.Round(_options.MinLoopSeconds * _sampleRate));

    private PlayerRefusedException LoopTooShort() =>
        new(CoreText.Format("Player.LoopTooShort", _options.MinLoopSeconds.ToString(CultureInfo.InvariantCulture)));

    /// <summary>Saves the loop with the open track's tempo when it changed (null when there is none). Lock held, a track open.</summary>
    private void SaveLoopLocked()
    {
        SavedLoop? saved = _loopSet ? new SavedLoop(Math.Round((double)_loopStart / _sampleRate, 6), Math.Round((double)_loopEnd / _sampleRate, 6)) : null;
        if (saved == _correction.Loop) return;
        _correction = _correction with { Loop = saved };
        _settings.SetTrackLoop(_info!.Id, saved);
    }

    /// <summary>Brings back the open track's saved loop, turned off; nothing when it has none or it no longer fits. Lock held.</summary>
    private void RestoreLoopLocked()
    {
        if (_correction.Loop is not { } saved) return;
        long start = MixerLogic.SecondsToSample(saved.Start, _sampleRate, _numSamples);
        long end = MixerLogic.SecondsToSample(saved.End, _sampleRate, _numSamples);
        if (end - start < MinLoopLocked()) return;
        (_loopStart, _loopEnd) = (start, end);
        _loopSet = true;
        _loopOn = false;
    }

    /// <summary>Turns the loop on or off; it stays set either way.</summary>
    /// <exception cref="PlayerRefusedException">No track, live mode, or no loop is set.</exception>
    public void SetLoopOn(bool on) => ChangeLoop(endMoved: false, () =>
    {
        if (!_loopSet) throw new PlayerRefusedException(CoreText.Get("Player.NoLoop"));
        _loopOn = on;
    });

    /// <summary>Removes the loop. Playback carries on from where it is.</summary>
    /// <exception cref="PlayerRefusedException">No track, or live mode.</exception>
    public void ClearLoop() => ChangeLoop(endMoved: false, () =>
    {
        _loopSet = false;
        _loopOn = false;
    });

    private void ChangeLoop(bool endMoved, Action change)
    {
        (PlayerSnapshot, long) published;
        PlayerRefusedException? refused = null;
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_liveFeed is not null || _liveInfo is not null) throw new PlayerRefusedException(CoreText.Get("Player.LoopNotLive"));
            if (_failure is not null) throw new PlayerRefusedException(_failure);
            if (_info is null) throw new PlayerRefusedException(CoreText.Get(_opening ? "Player.StillOpening" : "Player.OpenTrackFirst"));
            _closeSlack = 0;
            _relocate = -1;
            CatchUpTrainerLocked(); // the passes heard on the loop as it was
            change();
            if (!_loopSet || !_loopOn) StopTrainerLocked(); // the trainer needs the loop; a moved edge keeps it running
            SaveLoopLocked();
            try
            {
                if (_relocate >= 0) SeekFileLocked(_relocate, ref refused);
                else LoopChangedLocked(endMoved);
            }
            catch (PlayerRefusedException ex)
            {
                _wantPlay = false;
                _live = null;
                refused = ex;
            }
            finally
            {
                _closeSlack = 0;
                _relocate = -1;
            }
            if (_trOn) FollowRunLocked(fresh: false); // a run that carries on under the new loop is counted from here
            published = PublishLocked();
        }
        Raise(published);
        Wake();
        if (refused is not null) throw new PlayerRefusedException(refused.Message, refused);
    }

    /// <summary>The loop as the snapshot shows it, with what its edges sit on in the grid in effect now. Lock held.</summary>
    private PlayerLoop? LoopInfoLocked()
    {
        if (!_loopSet || _liveFeed is not null || _sampleRate <= 0) return null;
        var on = BeatSnap.Classify(_loopStart, _loopEnd, _effective);
        return new PlayerLoop((double)_loopStart / _sampleRate, (double)_loopEnd / _sampleRate, _loopOn, on.Snap, on.Bars);
    }

    /// <summary>Decides whether the run starting at <c>_pos</c> wraps. Lock held.</summary>
    private void StartRunLoopLocked()
    {
        _runLooping = _loopSet && _loopOn && LoopMath.Engages(_pos, _loopEnd);
        _runLoopStart = _loopStart;
        _runLoopEnd = _loopEnd;
        _afterWrap = false;
        _lastWrapOut = -1;
    }

    /// <summary>A file run with the current loop. Lock held.</summary>
    private LiveRun FileRunLocked(long anchor, long frameBase) =>
        new(_generation, anchor, _numSamples, _sampleRate, frameBase, _runLoopStart, _runLoopEnd, _runLooping);

    /// <summary>The run of a count-in: the clicks first, then the music from <paramref name="anchor"/>. Lock held.</summary>
    private LiveRun FileRunLocked(long anchor, long frameBase, long leadFrames, long beatFrames, int beats) =>
        new(_generation, anchor, _numSamples, _sampleRate, frameBase, _runLoopStart, _runLoopEnd, _runLooping, leadFrames, beatFrames, beats);

    /// <summary>The feed reached the loop's end: carry on from its start. Lock held.</summary>
    private void WrapLocked()
    {
        _fed = _runLoopStart;
        _afterWrap = true;
        _lastWrapOut = _outFed;
    }

    /// <summary>Applies the declick to <paramref name="n"/> frames of the block, which hold source frames from <paramref name="first"/>.</summary>
    private void ApplyLoopFades(long first, int n, int width)
    {
        int fade = LoopMath.FadeFrames(_runLoopStart, _runLoopEnd, _options.LoopFadeFrames);
        if (fade == 0) return;
        bool nearEnd = first + n > _runLoopEnd - fade;
        bool nearStart = _afterWrap && first < _runLoopStart + fade;
        if (!nearEnd && !nearStart)
        {
            _afterWrap = false;
            return;
        }
        var block = _block;
        for (int f = 0; f < n; f++)
        {
            float g = LoopMath.WrapGain(first + f, _runLoopStart, _runLoopEnd, fade, _afterWrap);
            if (g >= 1f) continue;
            int d = f * width;
            for (int k = 0; k < width; k++) block[d + k] *= g;
        }
    }

    /// <summary>
    /// The loop changed. While a run plays, the audio already queued stays when it is still right (no wrap queued, and
    /// not past the new end): only what is fed from now on follows the new loop. Otherwise the run starts again from
    /// the playhead, or from the loop's start when <paramref name="endMoved"/> put the end a moment behind the playhead
    /// (closing the loop there). Paused or buffering, the next run picks the loop up by itself. Lock held.
    /// </summary>
    private void LoopChangedLocked(bool endMoved)
    {
        if (!_wantPlay || _buffering || _live is not { } run || _liveFeed is not null) return;
        var clock = _audio.Clock;
        long pos = PositionLocked();
        bool looping = _loopSet && _loopOn;
        bool closing = endMoved && looping && LoopMath.Closes(pos, _loopStart, _loopEnd, LoopMath.CloseGrace(_sampleRate, _closeSlack));
        bool engaged = looping && (LoopMath.Engages(pos, _loopEnd) || closing);

        long consumed = -1;
        if (clock.Generation == run.Generation)
            consumed = PlaybackSpeed.Heard(0, clock, _sampleRate);
        bool wrapQueued = _lastWrapOut >= 0 && _lastWrapOut > consumed;
        // Still in the count-in: the position is the anchor and the queue holds clicks, so the run keeps its clicks and
        // only follows the new loop (or, when it must start again, counts in again).
        long elapsed = consumed - run.FrameBase;
        bool counting = consumed >= 0 && run.LeadFrames > 0 && elapsed < run.LeadFrames;

        if (consumed < 0 || wrapQueued || closing || (engaged && _fed > _loopEnd))
        {
            _pos = closing ? _loopStart : pos;
            _live = null;
            BeginRunLocked(countIn: counting, leadSkip: counting ? elapsed : 0);
            return;
        }

        if (counting)
        {
            _runLooping = engaged;
            _runLoopStart = _loopStart;
            _runLoopEnd = _loopEnd;
            _live = run with { LoopStart = _loopStart, LoopEnd = _loopEnd, Looping = engaged };
            return;
        }

        // Keep the queue: frames from here on play pos, pos + 1, ... up to _fed, then follow the new loop.
        _runLooping = engaged;
        _runLoopStart = _loopStart;
        _runLoopEnd = _loopEnd;
        _afterWrap = false;
        _lastWrapOut = -1;
        _anchor = pos;
        _live = FileRunLocked(pos, consumed);
    }
}
