using System.Collections.Concurrent;
using StemSplitter.ViewModels;

namespace StemSplitter.App.Tests;

/// <summary>
/// A dispatcher for tests that run a real host: work posted from the player's threads is queued and runs only when the
/// test pumps it, on the test's own thread, as the UI thread would run it. (<see cref="ImmediateDispatcher"/> would run
/// it on the player's thread, concurrently with the test, which no UI does.)
/// </summary>
internal sealed class PumpedDispatcher : IUiDispatcher
{
    private readonly ConcurrentQueue<Action> _queue = new();

    public bool CheckAccess() => false;

    public void Post(Action action) => _queue.Enqueue(action);

    public Task InvokeAsync(Action action)
    {
        var done = new TaskCompletionSource();
        _queue.Enqueue(() =>
        {
            try { action(); done.SetResult(); }
            catch (Exception ex) { done.SetException(ex); }
        });
        return done.Task;
    }

    /// <summary>Runs everything queued so far.</summary>
    public void Pump()
    {
        while (_queue.TryDequeue(out var action)) action();
    }
}
