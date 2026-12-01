using Avalonia;
using Avalonia.Headless;
using StemSplitter.Hosting;

[assembly: AvaloniaTestApplication(typeof(StemSplitter.App.Tests.TestAppBuilder))]

namespace StemSplitter.App.Tests;

/// <summary>Starts the real <c>App</c> on Avalonia's headless platform, with a test host (fakes, temp folders).</summary>
public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp()
    {
        var temp = Directory.CreateTempSubdirectory("stem-app-tests").FullName;
        var host = StemSplitterHost.Create(HostOptions.ForTests(temp));
        return AppBuilder.Configure(() => new global::StemSplitter.App.App(host))
            .UseHeadless(new AvaloniaHeadlessPlatformOptions());
    }
}
