using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Jobs;
using StemSplitter.Core.Library;
using StemSplitter.Core.Live;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Core.Settings;

namespace StemSplitter.Hosting;

public sealed partial class StemSplitterHost
{
    // M16 to M18: the live pipeline, capture sessions, input monitoring and recording.
    // Register here and nowhere else. Constructor injection only.
    private static void RegisterLive(IServiceCollection services, HostOptions options, PlatformKind os)
    {
        // M16: live sessions. The model is resolved when a session starts, not when the factory is built, so a host
        // without a model still starts. Capture commands (M17) start a session through the factory and hand it to
        // StemPlayer.EnterLive; capture.start --simulate uses StartSimulated.
        services.AddSingleton(new LiveSessionOptions());
        services.AddSingleton(sp => new LiveSessionFactory(
            () => sp.GetRequiredService<IWindowModel>(),
            sp.GetRequiredService<ITierPolicySource>(),
            sp.GetRequiredService<TierCalibrationStore>(),
            sp.GetRequiredService<StemLibrary>(),
            sp.GetRequiredService<SettingsStore>(),
            sp.GetRequiredService<IAudioDecoder>(),
            sp.GetRequiredService<IClock>(),
            sp.GetRequiredService<LiveSessionOptions>(),
            sp.GetRequiredService<ILoggerFactory>(),
            sp.GetRequiredService<LiveSessionRecovery>()));

        // M17: capture sessions. One controller turns the player into a live player on the same audio engine and mixer
        // as file playback, keeps the job worker off the model while the session runs, and puts the file track back
        // when it stops. The commands take it lazily, so a process that only splits files never builds it.
        services.AddSingleton(sp => new CaptureController(
            sp.GetRequiredService<ICaptureProvider>(),
            sp.GetRequiredService<LiveSessionFactory>(),
            sp.GetRequiredService<StemPlayer>(),
            sp.GetRequiredService<IJobManager>(),
            sp.GetRequiredService<IPermissions>(),
            sp.GetRequiredService<ITierPolicySource>(),
            sp.GetRequiredService<ILogger<CaptureController>>()));
        services.AddSingleton<ICaptureControl>(sp => sp.GetRequiredService<CaptureController>());

        // What a crash leaves in the library root: the AppHost runs it once at startup.
        services.AddSingleton(sp => new LiveSessionRecovery(
            sp.GetRequiredService<StemLibrary>(),
            sp.GetRequiredService<ILogger<LiveSessionRecovery>>()));
    }
}
