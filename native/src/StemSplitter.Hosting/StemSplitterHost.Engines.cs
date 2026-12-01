using Microsoft.Extensions.DependencyInjection;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Platform;
using StemSplitter.Engine.Python;

namespace StemSplitter.Hosting;

public sealed partial class StemSplitterHost
{
    // M4 (Python engine and sidecar), M5 (model store, tiers), M6 (native engine): ISeparator, IWindowModel factories.
    // Register here and nowhere else. Constructor injection only.
    private static void RegisterEngines(IServiceCollection services, HostOptions options, PlatformKind os)
    {
        // The separator is the same portable grid over whichever model is registered below.
        services.AddSingleton<ISeparator>(sp => new GridSeparator(sp.GetRequiredService<IWindowModel>()));

        // Tests get FakeWindowModel from RegisterFakes. Production runs the Python sidecar for now: it is both the
        // oracle and the fallback, and M5/M6 choose between it and the native model by tier and Engine Decision.
        // The sidecar starts the first time something resolves IWindowModel, not at host startup.
        if (options.UseFakes) return;
        // The interpreter comes from STEM_PYTHON or the repo's .venv until the settings store exists (it will pass
        // the setting engine.python.path as PythonWindowModelOptions.PythonPath).
        services.AddSingleton(new PythonWindowModelOptions());
        services.AddSingleton(new PythonInterpreterLocator(os: os));
        services.AddSingleton<IWindowModel, PythonWindowModel>();
    }
}
