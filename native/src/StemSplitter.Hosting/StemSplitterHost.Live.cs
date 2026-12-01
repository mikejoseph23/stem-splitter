using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Hardware;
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
            sp.GetRequiredService<ILoggerFactory>()));
    }
}
