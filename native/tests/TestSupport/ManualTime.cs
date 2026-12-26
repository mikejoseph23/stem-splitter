namespace StemSplitter.TestSupport;

/// <summary>Time that only moves when a test says so, timers included.</summary>
internal sealed class ManualTime : TimeProvider
{
    private readonly object _gate = new();
    private readonly List<Alarm> _alarms = new();
    private long _now;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() { lock (_gate) return _now; }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var alarm = new Alarm(this, callback, state);
        alarm.Change(dueTime, period);
        return alarm;
    }

    public void Advance(TimeSpan by)
    {
        List<Alarm> due;
        lock (_gate)
        {
            _now += by.Ticks;
            due = _alarms.Where(a => a.Due <= _now).OrderBy(a => a.Due).ToList();
            foreach (var a in due) _alarms.Remove(a);
        }
        foreach (var a in due) a.Fire(); // a repeating timer fires at most once for one move
    }

    /// <summary>How many timers are waiting; tests use it to know that a limit is running before they move time.</summary>
    public int Waiting { get { lock (_gate) return _alarms.Count; } }

    private sealed class Alarm(ManualTime owner, TimerCallback callback, object? state) : ITimer
    {
        public long Due;
        private TimeSpan _period = Timeout.InfiniteTimeSpan;
        private bool _gone;
        public void Fire()
        {
            callback(state);
            lock (owner._gate)
            {
                if (_gone || _period <= TimeSpan.Zero || owner._alarms.Contains(this)) return;
                Due = owner._now + _period.Ticks;
                owner._alarms.Add(this);
            }
        }
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (owner._gate)
            {
                owner._alarms.Remove(this);
                _period = period;
                if (dueTime == Timeout.InfiniteTimeSpan) return true;
                Due = owner._now + dueTime.Ticks;
                owner._alarms.Add(this);
            }
            return true;
        }
        public void Dispose() { lock (owner._gate) { _gone = true; owner._alarms.Remove(this); } }
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}
