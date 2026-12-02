namespace StemSplitter.ViewModels.Commands;

/// <summary>
/// Sends a value that changes many times a second (a fader being dragged) without flooding the command bus or letting
/// the player's echo of an older value pull the control back. The first value goes out at once; while it is in flight,
/// newer values replace each other and only the latest is sent next, at most once per <c>interval</c>. The last value
/// set is always the last one sent.
/// </summary>
/// <remarks>
/// <see cref="IsBusy"/> is true from the first <see cref="Post"/> until the latest value has been sent and the interval
/// after it has passed. A view model ignores the player's copy of the value while it is busy: anything the player
/// reports then is older than what the user is holding.
/// </remarks>
public sealed class LatestValueSender<T>
{
    /// <summary>About 40 commands a second: smooth to the ear (the engine ramps each change over 15 ms), light on the bus.</summary>
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromMilliseconds(25);

    private readonly Func<T, Task> _send;
    private readonly TimeSpan _interval;
    private readonly object _gate = new();
    private bool _running;
    private bool _hasPending;
    private T _pending = default!;
    private Task _loop = Task.CompletedTask;

    /// <param name="send">Sends one value; reports its own errors.</param>
    /// <param name="interval">The shortest gap between two sends.</param>
    public LatestValueSender(Func<T, Task> send, TimeSpan? interval = null)
    {
        _send = send;
        _interval = interval ?? DefaultInterval;
    }

    /// <summary>True while a value is waiting, in flight, or was sent less than one interval ago.</summary>
    public bool IsBusy
    {
        get { lock (_gate) return _running; }
    }

    /// <summary>Completes when nothing is waiting or in flight (tests).</summary>
    public Task Idle
    {
        get { lock (_gate) return _loop; }
    }

    /// <summary>Queues <paramref name="value"/>, replacing any value not sent yet. Returns at once.</summary>
    public void Post(T value)
    {
        lock (_gate)
        {
            _pending = value;
            _hasPending = true;
            if (_running) return;
            _running = true;
        }
        // Outside the lock: the send runs the command, which may raise state changes synchronously.
        var loop = Run();
        lock (_gate)
        {
            if (!loop.IsCompleted) _loop = loop;
        }
    }

    private async Task Run()
    {
        // The first send starts here, synchronously, so a single change costs no extra latency.
        while (true)
        {
            T value;
            lock (_gate)
            {
                if (!_hasPending)
                {
                    _running = false;
                    return;
                }
                value = _pending;
                _hasPending = false;
            }
            try { await _send(value); }
            catch (Exception) { /* the send reports its own failures; a broken send must not stop later values */ }
            if (_interval > TimeSpan.Zero) await Task.Delay(_interval);
        }
    }
}
