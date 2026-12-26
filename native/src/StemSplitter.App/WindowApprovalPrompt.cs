using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using StemSplitter.App.Views;
using StemSplitter.Core.LocalApi;
using StemSplitter.Core.Platform;
using StemSplitter.ViewModels;

namespace StemSplitter.App;

/// <summary>
/// Shows the approval question of the local API in an <see cref="ApprovalWindow"/>. The window stands above other apps' windows and asks
/// for the focus, which the system may refuse to an app in the background; the Dock icon or the taskbar button then says
/// that something waits. Afterwards the person is back in the app they came from.
/// </summary>
public sealed class WindowApprovalPrompt : IApprovalPrompt
{
    private readonly IAttention _attention;
    private readonly TimeProvider _time;

    public WindowApprovalPrompt(IAttention attention, TimeProvider? time = null)
    {
        _attention = attention;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>For <see cref="Hosting.HostOptions.ApprovalPrompt"/>.</summary>
    public static IApprovalPrompt Create(IServiceProvider services) => new WindowApprovalPrompt(services.GetRequiredService<IAttention>());

    /// <inheritdoc />
    public Task<ApprovalAnswer> AskAsync(ApiCaller app, string? movesTo, CancellationToken close) =>
        Dispatcher.UIThread.InvokeAsync(() => ShowAsync(app, movesTo, close));

    private async Task<ApprovalAnswer> ShowAsync(ApiCaller app, string? movesTo, CancellationToken close)
    {
        if (close.IsCancellationRequested) return ApprovalAnswer.NoAnswer;
        var vm = new ApprovalViewModel(app.Name, movesTo, _time);
        var window = new ApprovalWindow { DataContext = vm };
        using var withdrawn = close.Register(vm.Withdraw);
        IDisposable? signal = null;
        var before = _attention.RememberFront();
        try
        {
            window.Show();
            window.Activate();
            if (!window.IsActive) signal = _attention.Ask(window.TryGetPlatformHandle()?.Handle ?? 0);
            return await vm.Answer;
        }
        finally
        {
            signal?.Dispose();
            before.Dispose(); // first, or closing brings the main window to the front
            window.Close();
        }
    }
}
