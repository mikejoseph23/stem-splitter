using Microsoft.Extensions.DependencyInjection;
using StemSplitter.Core.Platform;
using StemSplitter.Platform.Linux;
using StemSplitter.Platform.Mac.Updates;
using StemSplitter.Platform.Windows;

namespace StemSplitter.Hosting;

public sealed partial class StemSplitterHost
{
    // D4: the updater. Register here and nowhere else. Constructor injection only.
    private static void RegisterUpdates(IServiceCollection services, HostOptions options, PlatformKind os)
    {
        // Only the app has a UI loop for an updater to run in; the CLI, MCP, the headless host and tests say so.
        if (!options.AppUpdates || options.UseFakes)
        {
            services.AddSingleton<IUpdateService>(new NoUpdates());
            return;
        }

        switch (os)
        {
            case PlatformKind.MacOS:
                // One instance behind both faces: the seam the view models use, and the start the app calls once Avalonia is up.
                services.AddSingleton<MacSparkleUpdates>();
                services.AddSingleton<IUpdateService>(sp => sp.GetRequiredService<MacSparkleUpdates>());
                services.AddSingleton<IStartsWithUi>(sp => sp.GetRequiredService<MacSparkleUpdates>());
                break;
            case PlatformKind.Windows:
                services.AddSingleton<IUpdateService, WindowsUpdates>();
                break;
            default:
                services.AddSingleton<IUpdateService, LinuxUpdates>();
                break;
        }
    }
}
