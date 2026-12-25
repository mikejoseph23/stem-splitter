using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StemSplitter.Core.Jobs;
using StemSplitter.Core.Library;
using StemSplitter.Core.LocalApi;
using StemSplitter.Core.Localization;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Settings;
using StemSplitter.Hosting.Api;
using StemSplitter.Platform;
using StemSplitter.Platform.Mac;
using StemSplitter.Platform.Mac.Api;
using StemSplitter.Platform.Windows;
using StemSplitter.Platform.Windows.Api;

namespace StemSplitter.Hosting;

public sealed partial class StemSplitterHost
{
    // S4: the local API for Play Music Online and the stem-splitter:// links. Register here and nowhere else.
    private static void RegisterLocalApi(IServiceCollection services, HostOptions options, PlatformKind os, AppPathsEnvironment env)
    {
        services.AddSingleton<ApprovedApps>();
        // Only the window app can ask the person. A program without a window answers no and stores nothing.
        services.AddSingleton<IApprovalPrompt>(options.ApprovalPrompt ?? (_ => new NoApprovalPrompt()));
        services.AddSingleton<IAttention>(_ => options.UseFakes ? new NoAttention()
            : OperatingSystem.IsMacOS() ? new MacAttention()
            : OperatingSystem.IsWindows() ? new WindowsAttention()
            : new NoAttention());
        services.AddSingleton(sp => new ApprovalDesk(sp.GetRequiredService<ApprovedApps>(), sp.GetRequiredService<IApprovalPrompt>(),
            logger: sp.GetService<ILogger<ApprovalDesk>>()));
        services.AddSingleton<ISongSplitter>(sp => new LibrarySongSplitter(
            sp.GetRequiredService<StemLibrary>, sp.GetRequiredService<JobManager>, () => EngineReason(sp.GetRequiredService<EngineReadiness>())));

        bool on = options.LocalApi && !options.UseFakes;
        services.AddSingleton<ILocalApiTransport>(sp => options.LocalApiTransport ?? Transport(sp, on, os, env));
        services.AddSingleton<IAppLinkRelay>(sp => on && OperatingSystem.IsWindows()
            ? new WindowsLinkRelay(sp.GetRequiredService<IAppPaths>())
            : new NoAppLinkRelay());

        services.AddSingleton(sp => new LocalApiServer(
            sp.GetRequiredService<ILocalApiTransport>(),
            sp.GetRequiredService<ISongSplitter>(),
            sp.GetRequiredService<ApprovalDesk>(),
            BuildSettings.AppVersion(typeof(BuildSettings).Assembly),
            logger: sp.GetService<ILogger<LocalApiServer>>()));
    }

    /// <summary>No attempt to load the model has ended: starting. One has, without a model: set-up isn't finished.</summary>
    private static ApiReason? EngineReason(EngineReadiness engine) =>
        engine.LoadedEngine is not null ? null : engine.Problem is null ? ApiReason.Starting : ApiReason.ModelMissing;

    internal static ILocalApiTransport Transport(IServiceProvider sp, bool on, PlatformKind os, AppPathsEnvironment env)
    {
        if (!on) return new NoLocalApiTransport(CoreText.Get("Api.AppOnly"));
        if (os == PlatformKind.Linux) return new NoLocalApiTransport(CoreText.Get("Api.NoneOnLinux"));
        var paths = LocalApiPaths.From(sp.GetRequiredService<IAppPaths>(), env);
        if (paths is null) return new NoLocalApiTransport(CoreText.Get("Api.PlainLibrary"));
        if (os == PlatformKind.MacOS && OperatingSystem.IsMacOS())
        {
            var settings = sp.GetRequiredService<SettingsStore>();
            // Asked at every connection, so switching developer mode off takes effect at once.
            var check = new MacCallerCheck(() => settings.DeveloperMode(env.GetEnvironmentVariable));
            return new LoopbackTransport(paths.EndpointFolder, check.Check, check.Availability);
        }
        if (os == PlatformKind.Windows && OperatingSystem.IsWindows())
            return new WindowsPipeTransport(paths.PipeName, new WindowsCallerCheck(WindowsCallerRules.PlayMusicOnline));
        return new NoLocalApiTransport(CoreText.Get("Api.CouldNotStart"));
    }
}
