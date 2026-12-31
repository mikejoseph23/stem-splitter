using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Handlers;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Hosting.Control;
using StemSplitter.Core.Localization;

namespace StemSplitter.Hosting;

public sealed partial class StemSplitterHost
{
    // M11: the command handlers, the in-process bus and the control server; M19: MCP support.
    // Register here and nowhere else. Constructor injection only.
    private static void RegisterCommands(IServiceCollection services, HostOptions options, PlatformKind os)
    {
        // Handlers that need something heavy (the player, the audio device, the job worker) take it as Lazy<T>, so a
        // process that only lists the library never builds them. PublicationOnly: a failed attempt is not remembered.
        services.AddTransient(typeof(Lazy<>), typeof(LazyService<>));

        if (options.UseFakes && options.FakeModelMissing)
        {
            // Registered after the engines, so these replace the fake model: nothing can run, and the reason is readable.
            string reason = CoreText.Get("Engine.HtdemucsMissing");
            services.AddSingleton<IWindowModelFactory>(new MissingModelFactory(reason));
            services.AddSingleton<IWindowModel>(_ => throw EngineException.ModelNotSetUp(reason));
        }

        services.AddSingleton<StemExporter>();
        services.AddSingleton(sp => new EngineReadiness(
            sp.GetRequiredService<TierPolicyHolder>(),
            sp.GetRequiredService<TierCalibrator>(),
            () => sp.GetRequiredService<IWindowModel>(),
            options.UseFakes,
            sp.GetRequiredService<ILogger<EngineReadiness>>()));
        services.AddSingleton<IEngineReadiness>(sp => sp.GetRequiredService<EngineReadiness>());

        // One handler per catalog command; a test asserts none is missing.
        services.AddSingleton<ICommandHandler, SplitHandler>();
        services.AddSingleton<ICommandHandler, ExportHandler>();
        services.AddSingleton<ICommandHandler, LibraryListHandler>();
        services.AddSingleton<ICommandHandler, LibraryInfoHandler>();
        services.AddSingleton<ICommandHandler, LibraryDeleteHandler>();
        services.AddSingleton<ICommandHandler, LibraryKeepHandler>();
        services.AddSingleton<ICommandHandler, LibraryShareHandler>();
        services.AddSingleton<ICommandHandler, AppsListHandler>();
        services.AddSingleton<ICommandHandler, AppsRemoveHandler>();
        services.AddSingleton<ICommandHandler, ModelsListHandler>();
        services.AddSingleton<ICommandHandler, ModelsInstallHandler>();
        services.AddSingleton<ICommandHandler, BenchHandler>();
        services.AddSingleton<ICommandHandler, DoctorHandler>();
        services.AddSingleton<ICommandHandler, StatusHandler>();
        services.AddSingleton<ICommandHandler, LevelsHandler>();
        services.AddSingleton<ICommandHandler, LoadHandler>();
        services.AddSingleton<ICommandHandler, PlayHandler>();
        services.AddSingleton<ICommandHandler, PauseHandler>();
        services.AddSingleton<ICommandHandler, SeekHandler>();
        services.AddSingleton<ICommandHandler, LoopSetHandler>();
        services.AddSingleton<ICommandHandler, LoopToggleHandler>();
        services.AddSingleton<ICommandHandler, LoopClearHandler>();
        services.AddSingleton<ICommandHandler, LoopBarsHandler>();
        services.AddSingleton<ICommandHandler, LoopShiftHandler>();
        services.AddSingleton<ICommandHandler, LoopScaleHandler>();
        services.AddSingleton<TapTempo>();
        services.AddSingleton<ICommandHandler, CountInSetHandler>();
        services.AddSingleton<ICommandHandler, TempoTapHandler>();
        services.AddSingleton<ICommandHandler, TempoClearHandler>();
        services.AddSingleton<ICommandHandler, TempoSetHandler>();
        services.AddSingleton<ICommandHandler, TempoGridHandler>();
        services.AddSingleton<ICommandHandler, StemGainHandler>();
        services.AddSingleton<ICommandHandler, StemMuteHandler>();
        services.AddSingleton<ICommandHandler, StemSoloHandler>();
        services.AddSingleton<ICommandHandler, MasterGainHandler>();
        services.AddSingleton<ICommandHandler, MixerResetHandler>();
        services.AddSingleton<ICommandHandler, SoloOthersHandler>();
        services.AddSingleton<ICommandHandler, PlaybackSpeedHandler>();
        services.AddSingleton<ICommandHandler, PlaybackTransposeHandler>();
        services.AddSingleton<ICommandHandler, TrainerSetHandler>();
        services.AddSingleton<ICommandHandler, TrainerStopHandler>();
        services.AddSingleton<ICommandHandler, DevicesListHandler>();
        services.AddSingleton<ICommandHandler, SettingsGetHandler>();
        services.AddSingleton<ICommandHandler, SettingsSetHandler>();
        services.AddSingleton<ICommandHandler, ShellRevealHandler>();
        services.AddSingleton<ICommandHandler, PermissionsRequestHandler>();
        services.AddSingleton<ICommandHandler, CaptureSourcesHandler>();
        services.AddSingleton<ICommandHandler, CaptureStartHandler>();
        services.AddSingleton<ICommandHandler, CaptureStopHandler>();
        services.AddSingleton<ICommandHandler, MonitorSetHandler>();
        services.AddSingleton<ICommandHandler, RecordStartHandler>();
        services.AddSingleton<ICommandHandler, RecordStopHandler>();
        RegisterRecording(services, options, os);

        services.AddSingleton<LocalCommandBus>();
        services.AddSingleton<ICommandBus>(sp => sp.GetRequiredService<LocalCommandBus>());

        // The control socket. Nothing listens until a head (the app, `stem-splitter host`) calls StartAsync.
        services.AddSingleton(sp => new ControlServer(
            sp.GetRequiredService<ICommandBus>(),
            sp.GetRequiredService<Lazy<IPlayer>>(),
            sp.GetRequiredService<IAppPaths>(),
            sp.GetRequiredService<ILogger<ControlServer>>()));
        services.AddSingleton<IControlStatus>(sp => sp.GetRequiredService<ControlServer>());
    }

    /// <summary><see cref="Lazy{T}"/> over a singleton, resolved on first use and retried after a failure.</summary>
    private sealed class LazyService<T> : Lazy<T> where T : notnull
    {
        public LazyService(IServiceProvider services) : base(() => services.GetRequiredService<T>(), LazyThreadSafetyMode.PublicationOnly) { }
    }

    /// <summary>A python-kind factory that says the model is not installed (the fake host with no model).</summary>
    private sealed class MissingModelFactory : IWindowModelFactory
    {
        private readonly string _reason;

        public MissingModelFactory(string reason) => _reason = reason;

        public string Kind => ModelManifest.PythonEngine;

        public Task<Capability> CheckAsync(ModelEntry entry, string modelDirectory, CancellationToken ct) =>
            Task.FromResult(Capability.No(_reason));

        public IWindowModel Create(ModelEntry entry, string modelDirectory) => throw EngineException.ModelNotSetUp(_reason);
    }
}
