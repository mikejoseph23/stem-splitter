using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using StemSplitter.Hosting;
using StemSplitter.ViewModels;

namespace StemSplitter.App;

public sealed class App : Application
{
    private readonly StemSplitterHost _host;

    public App(StemSplitterHost host) => _host = host;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow { DataContext = new MainWindowViewModel() };
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>The host this app was started with (views get what they need from view models, not from here).</summary>
    internal StemSplitterHost Host => _host;
}
