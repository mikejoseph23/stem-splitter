using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace StemSplitter.Core.Jobs;

public sealed partial class JobManager
{
    // Events go through a queue to one dedicated thread, so a subscriber can never stall the worker, and subscribers
    // see events in the order they happened.

    private readonly BlockingCollection<Action> _events = new();
    private readonly object _eventGate = new();
    private Thread? _pump;
    private int _pending;

    /// <inheritdoc />
    public IDisposable Subscribe(string? trackId, Action<JobEvent> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        var entry = new Subscription(trackId, handler);
        lock (_gate) _subs.Add(entry);
        return new Unsubscriber(() => { lock (_gate) _subs.Remove(entry); });
    }

    private sealed class Unsubscriber(Action remove) : IDisposable
    {
        public void Dispose() => remove();
    }

    private void Emit(JobEvent e)
    {
        Post(() =>
        {
            Action<JobEvent>[] targets;
            lock (_gate)
                targets = _subs.Where(s => s.TrackId is null || s.TrackId == e.TrackId).Select(s => s.Handler).ToArray();
            foreach (var handler in targets) Guarded(() => handler(e));
        });
        NotifySplit(e.TrackId);
    }

    private void Guarded(Action handler)
    {
        try { handler(); }
        catch (Exception ex) { _log.LogError(ex, "job subscriber failed"); }
    }

    private void Post(Action delivery)
    {
        lock (_eventGate)
        {
            if (_events.IsAddingCompleted) return;
            _pending++;
            if (_pump is null)
            {
                _pump = new Thread(Pump) { Name = "stem-events", IsBackground = true };
                _pump.Start();
            }
            _events.Add(delivery);
        }
    }

    private void Pump()
    {
        foreach (var delivery in _events.GetConsumingEnumerable())
        {
            try
            {
                Guarded(delivery);
            }
            finally
            {
                lock (_eventGate)
                {
                    _pending--;
                    Monitor.PulseAll(_eventGate);
                }
            }
        }
    }

    /// <summary>Blocks until every event raised so far has been handed to its subscribers. False on timeout.</summary>
    public bool FlushEvents(TimeSpan? timeout = null)
    {
        var deadline = timeout is { } t ? DateTime.UtcNow + t : (DateTime?)null;
        lock (_eventGate)
        {
            while (_pending > 0)
            {
                if (deadline is null) { Monitor.Wait(_eventGate); continue; }
                var left = deadline.Value - DateTime.UtcNow;
                if (left <= TimeSpan.Zero || !Monitor.Wait(_eventGate, left)) return _pending == 0;
            }
            return true;
        }
    }

    private void ShutDownEvents()
    {
        Thread? pump;
        lock (_eventGate)
        {
            if (!_events.IsAddingCompleted) _events.CompleteAdding();
            pump = _pump;
        }
        if (pump is not null && pump != Thread.CurrentThread) pump.Join(TimeSpan.FromSeconds(5));
    }
}
