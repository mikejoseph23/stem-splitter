using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StemSplitter.Core.Jobs;
using StemSplitter.Core.Library;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Core.Settings;
using StemSplitter.Core.Tempo;

namespace StemSplitter.Hosting;

public sealed partial class StemSplitterHost
{
    // M10: the settings store, the tier policy and the player. The AppHost (AppHost.cs) starts and stops them.
    // Register here and nowhere else. Constructor injection only.
    private static void RegisterPlayer(IServiceCollection services, HostOptions options, PlatformKind os)
    {
        // settings.json under the data root. Everything the user chose lives here, behind one store.
        services.AddSingleton(new SettingsStoreOptions());
        services.AddSingleton(sp => new SettingsStore(
            sp.GetRequiredService<IAppPaths>(),
            sp.GetRequiredService<SettingsStoreOptions>(),
            sp.GetRequiredService<ILogger<SettingsStore>>()));

        // What the machine's tier allows. The AppHost sets it once the first-run calibration has run.
        services.AddSingleton<TierPolicyHolder>();
        services.AddSingleton<ITierPolicySource>(sp => sp.GetRequiredService<TierPolicyHolder>());

        // The count-in's tempo and beat grid, detected from each track's separated drums on a thread of its own.
        services.AddSingleton<ITempoDetector>(sp => new TempoDetector(
            sp.GetRequiredService<StemLibrary>(),
            sp.GetRequiredService<ILogger<TempoDetector>>()));

        services.AddSingleton(new PlayerOptions());
        services.AddSingleton(sp => new StemPlayer(
            sp.GetRequiredService<StemLibrary>(),
            sp.GetRequiredService<IJobManager>(),
            sp.GetRequiredService<IAudioEngine>(),
            sp.GetRequiredService<SettingsStore>(),
            sp.GetRequiredService<ITierPolicySource>(),
            sp.GetRequiredService<PlayerOptions>(),
            sp.GetRequiredService<ILogger<StemPlayer>>(),
            sp.GetRequiredService<ITempoDetector>()));
        services.AddSingleton<IPlayer>(sp => sp.GetRequiredService<StemPlayer>());
    }
}
