using Microsoft.Extensions.DependencyInjection;
using StemSplitter.Core.Platform;

namespace StemSplitter.Hosting;

public sealed partial class StemSplitterHost
{
    // M4 (Python engine and sidecar), M5 (model store, tiers), M6 (native engine): ISeparator, IWindowModel factories.
    // Register here and nowhere else. Constructor injection only.
    private static void RegisterEngines(IServiceCollection services, HostOptions options, PlatformKind os)
    {
    }
}
