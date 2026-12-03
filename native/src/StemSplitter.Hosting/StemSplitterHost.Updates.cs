using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Updates;
using StemSplitter.Platform.Linux;
using StemSplitter.Platform.Mac.Updates;
using StemSplitter.Platform.Windows.Updates;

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
                // W5: the signed latest.json feed. update.json beside the program names the feed, this build's number and
                // the pinned publisher (a dev build has none: "This build has no update feed."). The verified MSI runs
                // once the app has exited: the container disposes the updater on the way out.
                services.AddSingleton<IInstallerTrust, AuthenticodeTrust>();
                services.AddSingleton<IInstallerLauncher, MsiInstallerLauncher>();
                services.AddSingleton(sp =>
                {
                    var channel = FeedUpdates.ReadChannel(AppContext.BaseDirectory, out string? problem);
                    return new FeedUpdates(channel, sp.GetRequiredService<IAppPaths>(), sp.GetRequiredService<IInstallerTrust>(),
                        sp.GetRequiredService<IInstallerLauncher>(), logger: sp.GetService<ILogger<FeedUpdates>>(), channelProblem: problem);
                });
                services.AddSingleton<IUpdateService>(sp => sp.GetRequiredService<FeedUpdates>());
                services.AddSingleton<IStartsWithUi>(sp => sp.GetRequiredService<FeedUpdates>());
                break;
            default:
                services.AddSingleton<IUpdateService, LinuxUpdates>();
                break;
        }
    }
}
