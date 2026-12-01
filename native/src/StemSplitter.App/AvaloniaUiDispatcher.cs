using Avalonia.Threading;
using StemSplitter.ViewModels;

namespace StemSplitter.App;

/// <summary>The head's <see cref="IUiDispatcher"/>, backed by Avalonia's UI thread.</summary>
public sealed class AvaloniaUiDispatcher : IUiDispatcher
{
    public bool CheckAccess() => Dispatcher.UIThread.CheckAccess();

    public void Post(Action action) => Dispatcher.UIThread.Post(action);

    public Task InvokeAsync(Action action) => Dispatcher.UIThread.InvokeAsync(action).GetTask();
}
