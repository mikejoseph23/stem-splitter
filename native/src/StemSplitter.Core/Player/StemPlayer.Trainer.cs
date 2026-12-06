using StemSplitter.Core.Localization;

namespace StemSplitter.Core.Player;

public sealed partial class StemPlayer
{
    // The speed trainer. While the loop repeats, the speed steps from the plan's start towards its target every few
    // passes (SpeedTrainer has the rules). A pass begins each time the loop's start is heard: at a wrap, or, for the first
    // pass only, where a run that began before the loop's start plays into it (a play or a count-in from the loop's
    // start). The trainer counts from the first of those after it starts, so the part of a pass that was already playing
    // when it started is not counted.
    //
    // Passes are counted from the audio clock on the feeder thread (Pump), never on the audio thread: the wraps of a run
    // are periodic in its frames (LoopMath.WrapsHeard), so the heard frame says how many have been heard. A run that ends
    // (a seek, a pause, a loop change, a flush) is caught up first, while the clock is still on its generation. A pass is
    // counted a moment before its wrap is heard, by SpeedTrainer.ChangeLead, so that a step made on it is heard at the
    // wrap. A step goes through the same path as a manual change of speed (minus stopping the trainer), so the count-in,
    // the clock and the snapshot behave alike; the pass number changes without a change event, like the position.

    private SpeedTrainerPlan? _trPlan;  // the plan of the trainer started on this track, or null (the snapshot's block is null)
    private bool _trOn;
    private int _trBoundaries;          // times the loop's start has been heard since the trainer started; the pass is max(1, this)
    private LiveRun? _trRun;            // the run whose wraps are being counted
    private long _trRunWraps;           // wraps of that run already counted
    private bool _trRunEntered;         // that run's entry into the loop has been counted, or came before the trainer started
    private bool _trTicking;            // a step is being applied (it may start the run again, which catches up)

    /// <summary>Why the speed trainer is not available in live mode.</summary>
    public static string TrainerNotLive => CoreText.Get("Player.TrainerNotLive");

    /// <inheritdoc />
    public void SetTrainer(TrainerChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        (PlayerSnapshot, long) published;
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_liveFeed is not null || _liveInfo is not null) throw new PlayerRefusedException(TrainerNotLive);
            if (_failure is not null) throw new PlayerRefusedException(_failure);
            if (_info is null) throw new PlayerRefusedException(CoreText.Get(_opening ? "Player.StillOpening" : "Player.OpenTrackFirst"));
            var saved = _settings.TrainerPlan;
            var plan = new SpeedTrainerPlan(change.Start ?? saved.Start, change.Step ?? saved.Step, change.Every ?? saved.Every, change.Target ?? saved.Target);
            if (SpeedTrainer.Problem(plan) is { } problem) throw new PlayerRefusedException(problem);

            if (!change.On)
            {
                _settings.TrainerPlan = plan;
                StopTrainerLocked();
            }
            else
            {
                if (!_loopSet || !_loopOn) throw new PlayerRefusedException(CoreText.Get("Player.TrainerNeedsLoop"));
                if (_audio.TimeStretch is { Supported: false } stretch)
                    throw new PlayerRefusedException(stretch.Reason ?? CoreText.Get("Player.SpeedUnavailable"));
                _settings.TrainerPlan = plan;
                _trPlan = plan;
                _trOn = true;
                _trBoundaries = 0;
                FollowRunLocked(fresh: true);
                ChangeSpeedLocked(plan.Start / 100.0);
            }
            published = PublishLocked();
        }
        Raise(published);
        Wake();
    }

    /// <inheritdoc />
    public void StopTrainer()
    {
        (PlayerSnapshot, long) published;
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_liveFeed is not null || _liveInfo is not null) throw new PlayerRefusedException(TrainerNotLive);
            if (!StopTrainerLocked()) return;
            published = PublishLocked();
        }
        Raise(published);
    }

    /// <summary>Stops the trainer, leaving the speed where it is and the block in the snapshot. False when it was not running. Lock held.</summary>
    private bool StopTrainerLocked()
    {
        if (!_trOn) return false;
        CatchUpTrainerLocked();
        _trOn = false;
        _trRun = null;
        return true;
    }

    /// <summary>Forgets the trainer (a load, a live session): its block leaves the snapshot. Lock held.</summary>
    private void ResetTrainerLocked()
    {
        _trOn = false;
        _trPlan = null;
        _trBoundaries = 0;
        _trRun = null;
    }

    /// <summary>The trainer as the snapshot shows it. Lock held.</summary>
    private PlayerTrainer? TrainerInfoLocked()
    {
        if (_trPlan is not { } plan || _liveFeed is not null || _liveInfo is not null) return null;
        int pass = Math.Max(1, _trBoundaries);
        return new PlayerTrainer(_trOn, plan.Start, plan.Step, plan.Every, plan.Target,
            SpeedTrainer.PassInStep(plan, pass), SpeedTrainer.PassesLeft(plan, pass), SpeedTrainer.IsDone(plan, pass));
    }

    /// <summary>
    /// Counts what has been heard of the run being followed before it ends or changes, so no pass is lost when a run is
    /// started again or stopped. The callers publish afterwards. Lock held.
    /// </summary>
    private void CatchUpTrainerLocked() => TickTrainerLocked(catchUp: true, out _);

    /// <summary>
    /// The feeder's trainer step: counts the passes heard since the last one and, when one completes a step, changes the
    /// speed. True when the speed changed (publish and raise); <paramref name="passMoved"/> when only the pass number did.
    /// The feeder counts the run it follows only while it is still the current run (one replaced within a generation
    /// stops counting at the catch-up made before it was replaced) and then follows the current run. A
    /// <paramref name="catchUp"/> counts the run it follows up to now even when the caller has already let go of it (its
    /// generation still decides) and leaves the following to the next feeder step. Lock held.
    /// </summary>
    private bool TickTrainerLocked(bool catchUp, out bool passMoved)
    {
        passMoved = false;
        if (_trTicking) return false;
        if (!_trOn || _trPlan is not { } plan)
        {
            _trRun = null;
            return false;
        }

        int heard = 0;
        if (_trRun is { Looping: true } run && (catchUp || ReferenceEquals(run, _live)) && Heard(run, plan, out long consumed))
        {
            if (!_trRunEntered && run.Anchor <= run.LoopStart && consumed >= run.LoopStart - run.Anchor)
            {
                // Played into the loop from before its start: the first pass begins (later passes begin only at a wrap).
                _trRunEntered = true;
                if (_trBoundaries == 0) heard++;
            }
            long wraps = LoopMath.WrapsHeard(run.Anchor, consumed, run.LoopStart, run.LoopEnd, engaged: true);
            if (wraps > _trRunWraps)
            {
                heard += (int)Math.Min(int.MaxValue / 2, wraps - _trRunWraps);
                _trRunWraps = wraps;
            }
        }
        if (!catchUp) FollowRunLocked(fresh: false);
        if (heard == 0) return false;

        int before = Math.Max(1, _trBoundaries);
        _trBoundaries += heard;
        int pass = Math.Max(1, _trBoundaries);
        passMoved = pass != before;
        double speed = SpeedTrainer.SpeedAtPass(plan, pass) / 100.0;
        if (Math.Abs(speed - _speed) < 1e-9) return false;
        _trTicking = true;
        try { ChangeSpeedLocked(speed); }
        finally { _trTicking = false; }
        return true;
    }

    /// <summary>
    /// Frames of <paramref name="run"/>'s music played by the time a change of speed made now is heard (the heard frame
    /// plus <see cref="SpeedTrainer.ChangeLead"/>); false when the clock is on another generation. Lock held.
    /// </summary>
    private bool Heard(LiveRun run, SpeedTrainerPlan plan, out long consumed)
    {
        consumed = 0;
        var clock = _audio.Clock;
        if (clock.Generation != run.Generation) return false;
        int nextSpeed = SpeedTrainer.SpeedAtPass(plan, _trBoundaries + 1);
        bool stretchedAfter = nextSpeed != 100 || _transpose != PlaybackTranspose.None;
        long ahead = SpeedTrainer.ChangeLead(clock, run.SampleRate, stretchedAfter);
        consumed = PlaybackSpeed.Heard(0, clock, run.SampleRate) - run.FrameBase - run.LeadFrames + ahead;
        return true;
    }

    /// <summary>
    /// Follows the current run when it changed. <paramref name="fresh"/> (the trainer just started): what the run has
    /// already played does not count. Otherwise the new run is counted from its first frame. Lock held.
    /// </summary>
    private void FollowRunLocked(bool fresh)
    {
        if (!fresh && ReferenceEquals(_trRun, _live)) return;
        _trRun = _live;
        _trRunWraps = 0;
        _trRunEntered = false;
        if (!fresh || _trRun is not { Looping: true } run || _trPlan is not { } plan || !Heard(run, plan, out long consumed)) return;
        _trRunWraps = LoopMath.WrapsHeard(run.Anchor, consumed, run.LoopStart, run.LoopEnd, engaged: true);
        _trRunEntered = run.Anchor > run.LoopStart || consumed >= run.LoopStart - run.Anchor || _trRunWraps > 0;
    }

    /// <summary>
    /// Changes the speed the way a manual change does, without the checks: the engine, a count-in that is still clicking
    /// (counted again at the new speed). False when it is the speed already. Lock held.
    /// </summary>
    private bool ChangeSpeedLocked(double speed)
    {
        if (speed == _speed) return false;
        double before = _speed;
        _speed = speed;
        ApplySpeedLocked();
        RecountLocked(before);
        return true;
    }
}
