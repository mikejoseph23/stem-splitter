using Microsoft.Extensions.DependencyInjection;
using StemSplitter.Core.Platform;

namespace StemSplitter.Hosting;

public sealed partial class StemSplitterHost
{
    // M7: the library, decode and the job manager.
    // Register here and nowhere else. Constructor injection only.
    private static void RegisterLibrary(IServiceCollection services, HostOptions options, PlatformKind os)
    {
    }
}
