using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using StemSplitter.App.Localization;
using StemSplitter.App.State;
using StemSplitter.Core.Diagnostics;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Library;
using StemSplitter.Core.LocalApi;
using StemSplitter.Core.Platform;
using StemSplitter.Hosting;
using StemSplitter.Hosting.Api;
using StemSplitter.Hosting.Control;
using StemSplitter.ViewModels;
using StemSplitter.ViewModels.Mock;
using StemSplitter.ViewModels.State;
using StemSplitter.ViewModels.Localization;

namespace StemSplitter.App;

public sealed class App : Application
{
    private readonly AppHost _app;
    private readonly AppLaunchOptions _options;
    private readonly CrashLog? _crashLog;
    private readonly CancellationTokenSource _stopping = new();
    private MockSession? _mock;
    private Task _startup = Task.CompletedTask;

    /// <summary>The app over a host that has been built but not started; the window starts it.</summary>
    /// <remarks>
    /// With a <paramref name="crashLog"/> (the real app), an exception that escapes on the UI thread is written to it and
    /// shown in the alert bar, and the app keeps running; failures the window catches itself are written to it too.
    /// Without one (tests), an exception on the UI thread is not caught.
    /// </remarks>
    public App(AppHost app, AppLaunchOptions? options = null, CrashLog? crashLog = null)
    {
        _app = app;
        _options = options ?? new AppLaunchOptions(false, false, false);
        _crashLog = crashLog;
    }

    /// <summary>The app over a built container (tests): wraps it in an <see cref="AppHost"/>.</summary>
    public App(StemSplitterHost host, AppLaunchOptions? options = null) : this(new AppHost(host), options) { }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var watchdog = _app.Host.Get<UiWatchdog>();
            // As input is handled, not sooner: a window that draws but doesn't take a click is stuck too.
            if (_crashLog is not null) watchdog.Start(answer => Dispatcher.UIThread.Post(answer, DispatcherPriority.Input));
            _app.StartWithUi(); // the lifecycle hook: what needs the UI loop (the updater) starts now, not after the model
            var vm = CreateViewModel(out var ready, out var debug);
            ApplicationMenu.Attach(this, vm.Updates);
            var window = new MainWindow { DataContext = vm, ShowActivated = !_options.Behind };
            desktop.MainWindow = window;
            // The approval question is a window of its own; it must not keep the app alive once the main window is closed.
            desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnMainWindowClose;
            if (debug is not null)
            {
                DebugMenu.Attach(window, debug);
                debug.QuitRequested += () => desktop.Shutdown();
            }
            if (_crashLog is { } log)
            {
                window.ReportFailure = log.Write;
                Dispatcher.UIThread.UnhandledException += (_, e) =>
                {
                    log.Write("Unhandled exception on the UI thread; the app kept running.", e.Exception);
                    vm.ShowError(ViewText.Format("Main.UnhandledError", UiText.Core(e.Exception.Message), log.FilePath));
                    e.Handled = true;
                };
            }
            desktop.Exit += (_, _) =>
            {
                _stopping.Cancel();
                try { _startup.Wait(TimeSpan.FromSeconds(30)); } // the host must not be disposed under a start that is still loading the model
                catch (AggregateException) { /* reported to the window already */ }
                vm.Dispose();
                _mock?.Dispose();
                watchdog.Dispose(); // nothing answers any more once the event loop has ended
            };
            _ = ShowAfterStart(vm, vm.InitializeAsync(ready));
            if (!_options.Mock) ReceiveLinks(desktop, window, vm);
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Restarts the app once sharing was turned on and nothing is going on, and keeps an open Settings sheet up to date.</summary>
    /// <remarks>Called off the UI thread and before the host starts: deciding where the songs are looks at the disk, and no app may be allowed before this listens.</remarks>
    private void FollowSharing(MainWindowViewModel vm)
    {
        void Refresh() => Dispatcher.UIThread.Post(() => { if (vm.Settings.IsOpen) _ = vm.Settings.Sharing.Refresh(); });
        var sharing = _app.Host.Get<LibrarySharing>();
        var restart = _app.Host.Get<SharingRestart>();
        sharing.TurnedOn += _ => Refresh();
        sharing.Refused += why => Dispatcher.UIThread.Post(() => vm.ShowError(UiText.Format("Sharing.AllowFailed", UiText.Core(why))));
        restart.Changed += Refresh;
        _app.Host.Get<LibraryMover>().Changed += Refresh;
        restart.Attach(byAllowing => Dispatcher.UIThread.Post(() =>
        {
            // After Allow the person is in the other app; the new window must not take them out of it.
            if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;
            if (restart.Relaunch(behind: byAllowing || desktop.MainWindow?.IsActive != true)) desktop.Shutdown();
        }));
    }

    /// <summary>
    /// <c>stem-splitter://</c> links: the one Windows started the app with, those macOS delivers, and those another copy
    /// hands over. "start" has done its work once the app runs; a running app only makes sure that the API can be found.
    /// </summary>
    private void ReceiveLinks(IClassicDesktopStyleApplicationLifetime desktop, MainWindow window, MainWindowViewModel vm)
    {
        void Open(AppLink? link)
        {
            if (link == AppLink.Start) _ = Task.Run(() => _app.Host.Get<LocalApiServer>().Announce()); // the app that sent it looks for the API
            if (link != AppLink.Setup) return;
            window.ComeForward();
            _ = vm.ShowSetup();
        }

        if (this.TryGetFeature<IActivatableLifetime>() is { } system)
            system.Activated += (_, e) => { if (e is ProtocolActivatedEventArgs opened) Open(AppLinks.Parse(opened.Uri.OriginalString)); };
        try
        {
            var relay = _app.Host.Get<IAppLinkRelay>().Receive(link => Dispatcher.UIThread.Post(() => Open(link)));
            desktop.Exit += (_, _) => relay.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            _crashLog?.Write("Links from other apps can't reach this copy.", ex);
        }
        Open(_options.Link);
    }

    /// <summary>
    /// The window's view model: over the mock (<c>--mock</c>), or over the real host. The window comes up at once; the host
    /// starts behind it (the model loads, and the very first launch measures the machine), the status window and the
    /// first-run sheet say so, and the first command that needs the model waits for it.
    /// </summary>
    private MainWindowViewModel CreateViewModel(out Task? ready, out DebugViewModel? debug)
    {
        var dispatcher = new AvaloniaUiDispatcher();
        debug = null;
        if (_options.Mock)
        {
            ready = null;
            _mock = new MockSession(new MockScenario
            {
                FirstRun = _options.FirstRun,
                Tier = _options.CpuTier ? HardwareTier.Cpu : HardwareTier.Gpu,
            });
            _mock.StartTicking();
            var mockVm = new MainWindowViewModel(_mock, _mock, dispatcher, _mock.Scenario, updates: _app.Host.Get<IUpdateService>(), services: WindowServices());
            mockVm.Live.SimulateEnabled = true; // the mock is for trying the screens out
            return mockVm;
        }

        var feed = new CorePlayerFeed();
        string? failure = null;
        MainWindowViewModel? vm = null;
        var started = new TaskCompletionSource();
        var bus = new GatedCommandBus(() => _app.Commands, started.Task, () => failure);
        vm = new MainWindowViewModel(bus, feed, dispatcher, updates: _app.Host.Get<IUpdateService>(), services: WindowServices());
        vm.Live.SimulateEnabled = _options.SimulateSource;
        debug = new DebugViewModel(bus, feed, new DebugOptions(
            _app.Settings.DeveloperMode(Environment.GetEnvironmentVariable),
            OperatingSystem.IsMacOS(),
            _app.Host.Options.Demo,
            _app.Host.Get<IAppRelauncher>(),
            _app.Host.Services.GetService(typeof(DemoSong)) as DemoSong), vm.ShowError);

        // An answer to the approval question, or one taken away from the command line, shows in an open Settings sheet at once.
        _app.Host.Get<ApprovedApps>().Changed += () => dispatcher.Post(() => { if (vm.Settings.IsOpen) _ = vm.Settings.RefreshApps(); });

        // What the engine is doing, in the status window and the first-run sheet while it loads.
        _app.Host.Get<EngineLoadMonitor>().Changed += (_, step) =>
            vm.ReportStartup(step.Stage == EngineLoadStage.Ready ? ViewText.Get("Main.MeasuringSpeed") : UiText.Core(step.Message));

        _startup = Task.Run(async () =>
        {
            try
            {
                FollowSharing(vm);
                await _app.StartWithControlAsync(_stopping.Token).ConfigureAwait(false);
                feed.Attach(_app.Player);
                feed.AttachSplits(_app.Jobs, id => _app.Library.FindSong(id)?.Label);
            }
            catch (ControlEndpointException ex)
            {
                failure = UiText.Core(ex.Message);
            }
            catch (OperationCanceledException)
            {
                failure = ViewText.Get("Main.ClosedWhileStarting");
            }
            catch (Exception ex)
            {
                failure = ViewText.Format("Main.CouldNotStart", UiText.Core(ex.Message));
                _crashLog?.Write("The host could not start.", ex);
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

    /// <summary>What the window reads from the platform besides commands: app icons, the browser, the M4A encoder, the export folder.</summary>
    private WindowServices WindowServices()
    {
        var encoder = _app.Host.Get<IPlatformEncoder>();
        return new WindowServices
        {
            AppIcons = _app.Host.Get<IAppIcons>(),
            Shell = _app.Host.Get<IShellIntegration>(),
            M4a = encoder.M4a,
            M4aBitsPerSecond = encoder.M4aBitsPerSecond,
            ExportFolder = _app.Host.Get<IAppPaths>().RecordingsRoot,
        };
    }

    /// <summary>Testing only: opens the sheet or drawer <c>STEM_SHOW</c> names once the window has started (<c>guide</c> opens the file <c>STEM_SHOW_FILE</c> the way a drop does, which shows the ffmpeg guide when the file needs ffmpeg and there is none).</summary>
    private async Task ShowAfterStart(MainWindowViewModel vm, Task initialized)
    {
        await initialized;
        switch (_options.Show)
        {
            case "settings": await vm.Settings.Open(); break;
            case "picker": await vm.Live.OpenPicker(); break;
            case "library": await vm.Library.Toggle(); break;
            case "library-review":
                await vm.Library.Open();
                if (vm.Library.ShowsHeadingLink) vm.Library.ToggleReviewCommand.Execute(null);
                break;
            case "settings-audio": await vm.Settings.OpenAt(SettingsPane.Audio); break;
            case "settings-songs": await vm.Settings.OpenAt(SettingsPane.ModelAndSongs); break;
            case "shortcuts": vm.Shortcuts.Open(); break;
            case "export": vm.ExportCurrent(); break;
            case "guide" when Environment.GetEnvironmentVariable("STEM_SHOW_FILE") is { Length: > 0 } file: await vm.OpenPaths([file]); break;
        }
    }

    /// <summary>The host this app was started with (views get what they need from view models, not from here).</summary>
    internal StemSplitterHost Host => _app.Host;
}
