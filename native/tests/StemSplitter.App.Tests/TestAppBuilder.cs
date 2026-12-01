using Avalonia;
using Avalonia.Headless;
using StemSplitter.Hosting;

[assembly: AvaloniaTestApplication(typeof(StemSplitter.App.Tests.TestAppBuilder))]

namespace StemSplitter.App.Tests;

/// <summary>
/// Starts the real <c>App</c> on Avalonia's headless platform, with a test host (fakes, temp folders). Skia draws real
/// pixels (headless drawing off) so the screenshot tests render what a user would see.
/// </summary>
public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp()
    {
        var temp = Directory.CreateTempSubdirectory("stem-app-tests").FullName;
        var host = StemSplitterHost.Create(HostOptions.ForTests(temp));
        return AppBuilder.Configure(() => new global::StemSplitter.App.App(host))
            .UseSkia()
            .WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false, UseSharedMouseDevice = true });
    }
}
