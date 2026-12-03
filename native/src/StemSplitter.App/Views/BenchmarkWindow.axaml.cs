using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using StemSplitter.ViewModels;

namespace StemSplitter.App.Views;

/// <summary>
/// The benchmark window. Views only: it hands the view model the two things only the UI framework can do (open a link,
/// set the clipboard), starts the model check when it opens and stops a run when it closes.
/// </summary>
public sealed partial class BenchmarkWindow : Window
{
    public BenchmarkWindow() => InitializeComponent();

    private BenchmarkViewModel? Vm => DataContext as BenchmarkViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (Vm is not { } vm) return;
        vm.OpenLink = async url =>
        {
            if (!await Launcher.LaunchUriAsync(new Uri(url)))
                throw new InvalidOperationException(Localization.ViewText.Get("Main.LinkNotOpened"));
        };
        vm.CopyText = async text =>
        {
            if (Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
        };
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (Vm is { } vm && !vm.IsRunning && !vm.IsDone) _ = vm.OpenAsync();
    }

    protected override void OnClosed(EventArgs e)
    {
        Vm?.Cancel();
        base.OnClosed(e);
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
