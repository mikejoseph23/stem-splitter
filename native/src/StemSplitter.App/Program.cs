using Avalonia;
using StemSplitter.Hosting;

namespace StemSplitter.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // The composition root builds every service once; the Application gets the host through its constructor, and
        // the window starts it (the model loads behind the window, not before it).
        var app = AppHost.Create(HostOptions.Production);
        try
        {
            return BuildAvaloniaApp(app, AppLaunchOptions.Parse(args)).StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            app.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    public static AppBuilder BuildAvaloniaApp(AppHost app, AppLaunchOptions? options = null) =>
        AppBuilder.Configure(() => new App(app, options))
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
