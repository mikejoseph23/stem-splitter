using System.Globalization;
using StemSplitter.Core.Localization;
using StemSplitter.Core.Mixer;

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

    /// <summary>
    /// Sets the loop and turns it on. Seconds are clamped to the track. Given only a start (or an end), the other end is
    /// kept when it still makes a loop, otherwise the track's end (or start); see <see cref="LoopMath.Resolve"/>.
    /// </summary>
    /// <exception cref="PlayerRefusedException">No track, live mode, neither end given, or the loop would be too short.</exception>
    public void SetLoop(double? startSeconds, double? endSeconds) => ChangeLoop(endMoved: endSeconds is not null, () =>
    {
        if (startSeconds is null && endSeconds is null) throw new PlayerRefusedException(CoreText.Get("Player.LoopNeedsPoint"));
        long? start = startSeconds is { } a ? MixerLogic.SecondsToSample(a, _sampleRate, _numSamples) : null;
        long? end = endSeconds is { } b ? MixerLogic.SecondsToSample(b, _sampleRate, _numSamples) : null;
        long min = Math.Max(1, (long)Math.Round(_options.MinLoopSeconds * _sampleRate));
        var region = LoopMath.Resolve(start, end, _loopSet ? (_loopStart, _loopEnd) : null, _numSamples, min)
            ?? throw new PlayerRefusedException(CoreText.Format("Player.LoopTooShort", _options.MinLoopSeconds.ToString(CultureInfo.InvariantCulture)));
        (_loopStart, _loopEnd) = region;
        _loopSet = true;
        _loopOn = true;
    });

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
            change();
            try { LoopChangedLocked(endMoved); }
            catch (PlayerRefusedException ex)
            {
                _wantPlay = false;
                _live = null;
                refused = ex;
            }
            published = PublishLocked();
        }
        Raise(published);
        Wake();
        if (refused is not null) throw new PlayerRefusedException(refused.Message, refused);
    }

    /// <summary>The loop as the snapshot shows it. Lock held.</summary>
    private PlayerLoop? LoopInfoLocked() =>
        !_loopSet || _liveFeed is not null || _sampleRate <= 0
            ? null
            : new PlayerLoop((double)_loopStart / _sampleRate, (double)_loopEnd / _sampleRate, _loopOn);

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
    private LiveRun FileRunLocked(long anchor, long frameBase, long leadFrames, long beatFrames) =>
        new(_generation, anchor, _numSamples, _sampleRate, frameBase, _runLoopStart, _runLoopEnd, _runLooping, leadFrames, beatFrames);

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
        long grace = (long)Math.Round(LoopMath.CloseGraceSeconds * _sampleRate);
        bool closing = endMoved && looping && pos > _loopEnd && pos - _loopEnd <= grace && pos >= _loopStart;
        bool engaged = looping && (LoopMath.Engages(pos, _loopEnd) || closing);

        long consumed = -1;
        if (clock.Generation == run.Generation)
            consumed = clock.FramesPlayed - (long)Math.Round(clock.OutputLatencySeconds * _sampleRate);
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
