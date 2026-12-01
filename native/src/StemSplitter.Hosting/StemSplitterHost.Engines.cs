using Microsoft.Extensions.DependencyInjection;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Models;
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

        // Model store and the registry of engine kinds. Tests never read STEM_MODEL_MANIFEST or STEM_TIER, so a
        // developer's shell cannot change a test's result.
        services.AddSingleton(new ModelStoreOptions(options.UseFakes ? null : Environment.GetEnvironmentVariable(ModelStoreOptions.ManifestEnvironmentVariable)));
        services.AddSingleton(sp => new ModelStore(sp.GetRequiredService<IAppPaths>(), sp.GetRequiredService<ModelStoreOptions>()));
        services.AddSingleton<WindowModelRegistry>();

        // Hardware tier and benchmark. The calibration lives in settings.json until the settings store takes it over.
        services.AddSingleton<IMachineInfoProvider, MachineInfoProvider>();
        services.AddSingleton<SettingsJsonFile>();
        services.AddSingleton<TierCalibrationStore>();
        services.AddSingleton(sp => new TierCalibrator(
            sp.GetRequiredService<TierCalibrationStore>(),
            sp.GetRequiredService<IMachineInfoProvider>(),
            sp.GetRequiredService<IClock>(),
            options.UseFakes ? _ => null : Environment.GetEnvironmentVariable));
        services.AddSingleton<BenchmarkRunner>();

        // Tests get FakeWindowModel from RegisterFakes. Production runs the Python sidecar for now: it is both the
        // oracle and the fallback, and M6 chooses between it and the native model by tier and Engine Decision.
        // The sidecar starts the first time something resolves IWindowModel, not at host startup.
        if (options.UseFakes)
        {
            services.AddSingleton<IWindowModelFactory, FakeWindowModelFactory>();
            return;
        }
        // The interpreter comes from STEM_PYTHON or the repo's .venv until the settings store exists (it will pass
        // the setting engine.python.path as PythonWindowModelOptions.PythonPath).
        services.AddSingleton(new PythonWindowModelOptions());
        services.AddSingleton(new PythonInterpreterLocator(os: os));
        services.AddSingleton<IWindowModel, PythonWindowModel>();
        services.AddSingleton<IWindowModelFactory, PythonWindowModelFactory>();
    }
}
