using Microsoft.Extensions.DependencyInjection;
using StemSplitter.Core.Platform;

namespace StemSplitter.Hosting;

public sealed partial class StemSplitterHost
{
    // M11: the command bus, the control server; M19: MCP support.
    // Register here and nowhere else. Constructor injection only.
    private static void RegisterCommands(IServiceCollection services, HostOptions options, PlatformKind os)
    {
    }
}
