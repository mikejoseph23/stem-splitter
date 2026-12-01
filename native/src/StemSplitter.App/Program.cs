using Avalonia;
using StemSplitter.Hosting;

namespace StemSplitter.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // The composition root builds every service once; the Application gets the host through its constructor.
        var host = StemSplitterHost.Create(HostOptions.Production);
        try
        {
            return BuildAvaloniaApp(host, AppLaunchOptions.Parse(args)).StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            host.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    public static AppBuilder BuildAvaloniaApp(StemSplitterHost host, AppLaunchOptions? options = null) =>
        AppBuilder.Configure(() => new App(host, options))
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
