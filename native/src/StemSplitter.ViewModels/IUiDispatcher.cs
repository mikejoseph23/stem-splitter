namespace StemSplitter.ViewModels;

/// <summary>
/// Gets work onto the UI thread. Declared here so view models never reference a UI framework; the head
/// (<c>StemSplitter.App</c>) implements it, and tests use <see cref="ImmediateDispatcher"/>.
/// </summary>
public interface IUiDispatcher
{
    /// <summary>True when the caller is already on the UI thread.</summary>
    bool CheckAccess();

    /// <summary>Queues <paramref name="action"/> on the UI thread and returns immediately.</summary>
    void Post(Action action);

    /// <summary>Runs <paramref name="action"/> on the UI thread and completes when it has run.</summary>
    Task InvokeAsync(Action action);
}

/// <summary>A dispatcher for tests: runs everything inline on the calling thread.</summary>
public sealed class ImmediateDispatcher : IUiDispatcher
{
    /// <inheritdoc />
    public bool CheckAccess() => true;

    /// <inheritdoc />
    public void Post(Action action) => action();

    /// <inheritdoc />
    public Task InvokeAsync(Action action)
    {
        action();
        return Task.CompletedTask;
    }
}
