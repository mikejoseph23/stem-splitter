using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using StemSplitter.Core.Commands;
using StemSplitter.Hosting;
using StemSplitter.ViewModels;
using StemSplitter.ViewModels.Mock;
using StemSplitter.ViewModels.State;

namespace StemSplitter.App;

public sealed class App : Application
{
    private readonly StemSplitterHost _host;
    private readonly AppLaunchOptions _options;
    private MockSession? _mock;

    public App(StemSplitterHost host, AppLaunchOptions? options = null)
    {
        _host = host;
        _options = options ?? new AppLaunchOptions(false, false, false);
    }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = CreateViewModel();
            desktop.MainWindow = new MainWindow { DataContext = vm };
            desktop.Exit += (_, _) =>
            {
                vm.Dispose();
                _mock?.Dispose();
            };
            _ = vm.InitializeAsync();
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// The window's view model over the mock (<c>--mock</c>), or over the bus and state feed the host provides. Until
    /// M14 registers those, an <see cref="OfflineSession"/> says plainly that no player is connected.
    /// </summary>
    private MainWindowViewModel CreateViewModel()
    {
        var dispatcher = new AvaloniaUiDispatcher();
        if (_options.Mock)
        {
            _mock = new MockSession(new MockScenario
            {
                FirstRun = _options.FirstRun,
                Tier = _options.CpuTier ? HardwareTier.Cpu : HardwareTier.Gpu,
            });
            _mock.StartTicking();
            return new MainWindowViewModel(_mock, _mock, dispatcher, _mock.Scenario);
        }

        var bus = _host.Services.GetService(typeof(ICommandBus)) as ICommandBus;
        var feed = _host.Services.GetService(typeof(IPlayerStateFeed)) as IPlayerStateFeed;
        if (bus is null || feed is null)
        {
            var offline = new OfflineSession();
            return new MainWindowViewModel(offline, offline, dispatcher);
        }
        return new MainWindowViewModel(bus, feed, dispatcher);
    }

    /// <summary>The host this app was started with (views get what they need from view models, not from here).</summary>
    internal StemSplitterHost Host => _host;
}
