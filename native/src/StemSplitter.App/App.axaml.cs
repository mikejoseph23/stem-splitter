using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using StemSplitter.App.State;
using StemSplitter.Core.Engine;
using StemSplitter.Hosting;
using StemSplitter.Hosting.Control;
using StemSplitter.ViewModels;
using StemSplitter.ViewModels.Mock;
using StemSplitter.ViewModels.State;

namespace StemSplitter.App;

public sealed class App : Application
{
    private readonly AppHost _app;
    private readonly AppLaunchOptions _options;
    private readonly CancellationTokenSource _stopping = new();
    private MockSession? _mock;
    private Task _startup = Task.CompletedTask;

    /// <summary>The app over a host that has been built but not started; the window starts it.</summary>
    public App(AppHost app, AppLaunchOptions? options = null)
    {
        _app = app;
        _options = options ?? new AppLaunchOptions(false, false, false);
    }

    /// <summary>The app over a built container (tests): wraps it in an <see cref="AppHost"/>.</summary>
    public App(StemSplitterHost host, AppLaunchOptions? options = null) : this(new AppHost(host), options) { }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = CreateViewModel(out var ready);
            desktop.MainWindow = new MainWindow { DataContext = vm };
            desktop.Exit += (_, _) =>
            {
                _stopping.Cancel();
                try { _startup.Wait(TimeSpan.FromSeconds(30)); } // the host must not be disposed under a start that is still loading the model
                catch (AggregateException) { /* reported to the window already */ }
                vm.Dispose();
                _mock?.Dispose();
            };
            _ = vm.InitializeAsync(ready);
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// The window's view model: over the mock (<c>--mock</c>), or over the real host. The window comes up at once; the host
    /// starts behind it (the model loads, and the very first launch measures the machine), the status window and the
    /// first-run sheet say so, and the first command that needs the model waits for it.
    /// </summary>
    private MainWindowViewModel CreateViewModel(out Task? ready)
    {
        var dispatcher = new AvaloniaUiDispatcher();
        if (_options.Mock)
        {
            ready = null;
            _mock = new MockSession(new MockScenario
            {
                FirstRun = _options.FirstRun,
                Tier = _options.CpuTier ? HardwareTier.Cpu : HardwareTier.Gpu,
            });
            _mock.StartTicking();
            var mockVm = new MainWindowViewModel(_mock, _mock, dispatcher, _mock.Scenario);
            mockVm.Live.SimulateEnabled = true; // the mock is for trying the screens out
            return mockVm;
        }

        var feed = new CorePlayerFeed();
        string? failure = null;
        MainWindowViewModel? vm = null;
        var started = new TaskCompletionSource();
        var bus = new GatedCommandBus(() => _app.Commands, started.Task, () => failure);
        vm = new MainWindowViewModel(bus, feed, dispatcher);
        vm.Live.SimulateEnabled = _options.SimulateSource;

        // What the engine is doing, in the status window and the first-run sheet while it loads.
        _app.Host.Get<EngineLoadMonitor>().Changed += (_, step) =>
            vm.ReportStartup(step.Stage == EngineLoadStage.Ready ? "Measuring this computer's speed" : step.Message);

        _startup = Task.Run(async () =>
        {
            try
            {
                await _app.StartWithControlAsync(_stopping.Token).ConfigureAwait(false);
                feed.Attach(_app.Player);
            }
            catch (ControlEndpointException ex)
            {
                failure = ex.Message;
            }
            catch (OperationCanceledException)
            {
                failure = "Stem Splitter was closed while it was starting.";
            }
            catch (Exception ex)
            {
                failure = $"Stem Splitter could not start: {ex.Message}";
            }
            finally
            {
                started.SetResult();
                if (failure is not null) dispatcher.Post(() => vm.ShowError(failure));
            }
        });
        ready = started.Task;
        return vm;
    }

    /// <summary>The host this app was started with (views get what they need from view models, not from here).</summary>
    internal StemSplitterHost Host => _app.Host;
}
