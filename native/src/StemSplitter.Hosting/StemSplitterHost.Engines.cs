using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Settings;
using StemSplitter.Engine.Native;
using StemSplitter.Engine.Onnx;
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

        // Model store and the registry of engine kinds. Tests never read STEM_MODEL_MANIFEST, STEM_TIER or
        // STEM_ENGINE, so a developer's shell cannot change a test's result.
        // bundle: sources (the weightless model templates, D7) resolve in the app bundle's Contents/Resources, or next to
        // the program outside a bundle (where there are none, so a build entry says the template is missing).
        services.AddSingleton(new ModelStoreOptions(options.UseFakes ? null : Environment.GetEnvironmentVariable(ModelStoreOptions.ManifestEnvironmentVariable))
        {
            BundleRoot = ModelStoreOptions.DefaultBundleRoot(AppContext.BaseDirectory),
        });
        // The consent record a build entry needs before Meta's checkpoint is fetched (the Consent contract), once per data root.
        services.AddSingleton(sp => new ModelConsentStore(sp.GetRequiredService<IAppPaths>(), sp.GetRequiredService<IClock>()));
        services.AddSingleton(sp => new ModelStore(sp.GetRequiredService<IAppPaths>(), sp.GetRequiredService<ModelStoreOptions>(),
            consent: sp.GetRequiredService<ModelConsentStore>()));
        // The manifest names the engine a model prefers: coreml for htdemucs (built from Meta's checkpoint on this Mac,
        // or installed by scripts/export_native_model.py). When that engine cannot run here (not set up yet, another
        // OS), the registry falls back to python; STEM_ENGINE=python forces the sidecar.
        services.AddSingleton(new WindowModelRegistryOptions(
            ForcedEngine: options.UseFakes ? null : Environment.GetEnvironmentVariable(WindowModelRegistryOptions.EngineEnvironmentVariable),
            FallbackEngine: ModelManifest.PythonEngine));
        services.AddSingleton(sp => new WindowModelRegistry(
            sp.GetRequiredService<ModelStore>(),
            sp.GetServices<IWindowModelFactory>(),
            sp.GetRequiredService<WindowModelRegistryOptions>(),
            sp.GetRequiredService<ILogger<WindowModelRegistry>>()));
        services.AddSingleton<EngineLoadMonitor>();

        // Hardware tier and benchmark. The calibration is a key in settings.json, through the settings store.
        services.AddSingleton<IMachineInfoProvider, MachineInfoProvider>();
        services.AddSingleton<TierCalibrationStore>();
        services.AddSingleton(sp => new TierCalibrator(
            sp.GetRequiredService<TierCalibrationStore>(),
            sp.GetRequiredService<IMachineInfoProvider>(),
            sp.GetRequiredService<IClock>(),
            options.UseFakes ? _ => null : Environment.GetEnvironmentVariable));
        services.AddSingleton<BenchmarkRunner>();
        // The short report a tester sends back (M23): the OS version and GPU, and the build's report address.
        if (options.UseFakes)
            services.AddSingleton<ISystemDetailsProvider>(new FixedSystemDetailsProvider(new SystemDetails("macOS", "15.0", "Test GPU")));
        else
            services.AddSingleton<ISystemDetailsProvider, SystemDetailsProvider>();
        services.AddSingleton(BuildSettings.BenchmarkShare());

        // Tests get FakeWindowModel from RegisterFakes, and a python factory that builds fakes.
        if (options.UseFakes)
        {
            services.AddSingleton<IWindowModelFactory, FakeWindowModelFactory>();
            return;
        }

        // The interpreter is the setting engine.python.path when set, else STEM_PYTHON, else the repo's .venv.
        services.AddSingleton(sp => new PythonWindowModelOptions { PythonPath = sp.GetRequiredService<SettingsStore>().PythonPath });
        services.AddSingleton(new PythonInterpreterLocator(os: os));
        services.AddSingleton<IWindowModelFactory, PythonWindowModelFactory>();

        // The native engine: Core ML on macOS. On other OSes the factory still registers and reports, in one
        // sentence, why it cannot run, so a manifest entry for it gives a readable reason and falls back to python
        // (Windows and Linux use the onnx engine below).
        services.AddSingleton(new NativeWindowModelOptions());
        services.AddSingleton<IWindowModelFactory>(sp => new NativeWindowModelFactory(
            sp.GetRequiredService<NativeWindowModelOptions>(), sp.GetRequiredService<ILoggerFactory>()));

        // The ONNX engine (W1): DirectML with a load self-check, the CPU provider as the fallback. Registered where its
        // native runtime ships: the Windows build, and the Linux build (L1), which has the CPU provider only. On macOS the
        // Core ML engine stays the only native engine and the app's behavior does not change.
        // STEM_ONNX_PROVIDER=cpu|directml|auto forces a provider (auto by default; auto is the CPU where DirectML is absent).
        if (os is PlatformKind.Windows or PlatformKind.Linux || options.OnnxEngineOnEveryOS)
        {
            services.AddSingleton(new OnnxWindowModelOptions
            {
                Provider = OnnxProviderNames.ParseChoice(Environment.GetEnvironmentVariable(OnnxProviderNames.EnvironmentVariable)),
            });
            services.AddSingleton<IWindowModelFactory>(sp => new OnnxWindowModelFactory(
                sp.GetRequiredService<OnnxWindowModelOptions>(), sp.GetRequiredService<ILoggerFactory>()));
        }

        // The app's model: the default model on whichever engine the registry picks. Built the first time something
        // resolves it (the job manager does), not at host startup. Loading takes a fraction of a second for Core ML
        // with a compiled cache, a few seconds for a first compile or the Python sidecar; progress goes to the
        // EngineLoadMonitor. Nothing can run it: EngineException with the readable reason, as before.
        services.AddSingleton<IWindowModel>(sp =>
        {
            var registry = sp.GetRequiredService<WindowModelRegistry>();
            var monitor = sp.GetRequiredService<EngineLoadMonitor>();
            // Off the caller's thread: the registry awaits file and process I/O, and the caller may be a UI thread.
            return Task.Run(() => registry.CreateAsync(DefaultManifest.DefaultModelId, monitor)).GetAwaiter().GetResult();
        });
    }
}
