using Avalonia;
using StemSplitter.App.Localization;
using StemSplitter.Core.Platform;
using StemSplitter.Hosting;

namespace StemSplitter.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        AppRestart.WaitForPrevious(args); // a restart: the copy before this one still owns the library and its links
        // The composition root builds every service once; the Application gets the host through its constructor, and
        // the window starts it (the model loads behind the window, not before it).
        // STEM_DEMO=1 (screenshots and demos only) swaps in a silent device and simulated capture sources.
        var app = AppHost.Create(HostOptions.App.WithDemoFrom(Environment.GetEnvironmentVariable) with { ApprovalPrompt = WindowApprovalPrompt.Create });
        var options = AppLaunchOptions.Parse(args);
        if (options.Link is { } link && app.Host.Get<IAppLinkRelay>().HandOver(link))
        {
            app.DisposeAsync().AsTask().GetAwaiter().GetResult();
            return 0; // the running copy has the link
        }
        using var crashLog = new CrashLog(app.Host.Get<IAppPaths>().LogsRoot).StartWatching();
        try
        {
            // The display language is set before anything is built, so every view and view model reads its words in it.
            var culture = DisplayLanguage.Apply(app.Settings.Language);
            return BuildAvaloniaApp(app, options, crashLog)
                .With(DisplayLanguage.Fonts(culture))
                .StartWithClassicDesktopLifetime(options.Link is null ? args : []);
        }
        catch (Exception ex)
        {
            // An exception thrown inside a callback from the OS (a drop, a key, a mouse event) stops the event loop and
            // surfaces here. Write it down before the process ends.
            crashLog.Write("The window's event loop stopped on an exception; the app is closing.", ex);
            throw;
        }
        finally
        {
            app.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    public static AppBuilder BuildAvaloniaApp(AppHost app, AppLaunchOptions? options = null, CrashLog? crashLog = null) =>
        AppBuilder.Configure(() => new App(app, options, crashLog))
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
