using Microsoft.Extensions.DependencyInjection;
using StemSplitter.Core.Platform;

namespace StemSplitter.Hosting;

public sealed partial class StemSplitterHost
{
    // M16 to M18: the live pipeline, capture sessions, input monitoring and recording.
    // Register here and nowhere else. Constructor injection only.
    private static void RegisterLive(IServiceCollection services, HostOptions options, PlatformKind os)
    {
    }
}
