using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace StemSplitter.Core.Diagnostics;

/// <summary>
/// Writes a line when the UI thread hasn't answered for about five seconds, and another when it answers again. A window that
/// hangs leaves no other trace: nothing throws, and a force quit writes nothing.
/// </summary>
/// <remarks>It has a thread of its own, because the thread pool may be what is stuck.</remarks>
public sealed class UiWatchdog : IDisposable
{
    /// <summary>How long the UI thread may be silent.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    /// <summary>How often it is asked.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);

    private readonly Func<string?> _running;
    private readonly TimeProvider _time;
    private readonly ILogger _log;
    private readonly ManualResetEventSlim _stop = new();
    private Action<Action>? _post;
    private Thread? _thread;
    private volatile bool _answered;
    private long _looked;
    private TimeSpan _silent;
    private bool _told;

    /// <param name="running">The commands that are running, for the line: often what the window waits for.</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">Where the lines go.</param>
    public UiWatchdog(Func<string?>? running = null, TimeProvider? time = null, ILogger<UiWatchdog>? logger = null)
    {
        _running = running ?? (() => null);
        _time = time ?? TimeProvider.System;
        _log = logger ?? NullLogger<UiWatchdog>.Instance;
    }

    /// <summary>Starts watching. <paramref name="post"/> queues work for the UI thread and returns at once.</summary>
    public void Start(Action<Action> post)
    {
        if (_thread is not null) return;
        Begin(post);
        _thread = new Thread(() => { while (!_stop.Wait(Interval)) Look(); }) { Name = "stem-ui-watchdog", IsBackground = true };
        _thread.Start();
    }

    /// <summary><see cref="Start"/> without the thread: a test calls <see cref="Look"/> itself.</summary>
    internal void Begin(Action<Action> post)
    {
        _post = post;
        _looked = _time.GetTimestamp();
        Ask();
    }

    /// <summary>One look, a second after the last.</summary>
    internal void Look()
    {
        long now = _time.GetTimestamp();
        var passed = _time.GetElapsedTime(_looked, now);
        _looked = now;
        // Much more than the interval: the computer slept, or this thread did. That says nothing about the UI thread.
        _silent += passed < 2 * Interval ? passed : 2 * Interval;
        if (_answered)
        {
            if (_told) _log.LogWarning("the window answers again after about {Seconds:0} s", _silent.TotalSeconds);
            _told = false;
            Ask();
        }
        else if (!_told && _silent >= Limit)
        {
            _told = true;
            _log.LogWarning("the window hasn't answered for {Seconds:0} s; commands running: {Commands}; thread pool: {Threads} threads, {Waiting} waiting",
                _silent.TotalSeconds, _running(), ThreadPool.ThreadCount, ThreadPool.PendingWorkItemCount);
        }
    }

    private void Ask()
    {
        _silent = TimeSpan.Zero;
        _answered = false;
        _post!(() => _answered = true);
    }

    /// <summary>Stops watching.</summary>
    public void Dispose()
    {
        _stop.Set();
        _thread?.Join(Interval);
    }
}
