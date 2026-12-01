using Microsoft.Extensions.DependencyInjection;
using StemSplitter.Core.Platform;

namespace StemSplitter.Hosting;

public sealed partial class StemSplitterHost
{
    // M10: the player core, mixer and the AppHost.
    // Register here and nowhere else. Constructor injection only.
    private static void RegisterPlayer(IServiceCollection services, HostOptions options, PlatformKind os)
    {
    }
}
