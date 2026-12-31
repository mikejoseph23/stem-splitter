using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Diagnostics;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Library;
using StemSplitter.Core.Localization;
using StemSplitter.Core.Platform;
using StemSplitter.Platform;
using StemSplitter.Platform.Audio;
using StemSplitter.Platform.Linux;
using StemSplitter.Platform.Mac;
using StemSplitter.Platform.Windows;

namespace StemSplitter.Hosting;

/// <summary>
/// The composition root: the one place services are registered. The app, the CLI, the headless host and the tests all
/// call <see cref="Create"/>. Nothing else in the solution touches an <see cref="IServiceCollection"/>, and there is
/// no static service locator: types receive what they need through their constructors.
/// </summary>
public sealed partial class StemSplitterHost : IAsyncDisposable
{
    private readonly ServiceProvider _provider;

    private StemSplitterHost(ServiceProvider provider, HostOptions options)
    {
        _provider = provider;
        Options = options;
    }

    /// <summary>The options this host was built from.</summary>
    public HostOptions Options { get; }

    /// <summary>The built container. Prefer resolving once at the edge (a head's startup) and passing things on.</summary>
    public IServiceProvider Services => _provider;

    /// <summary>Resolves a required service.</summary>
    public T Get<T>() where T : notnull => _provider.GetRequiredService<T>();

    /// <summary>Builds the container for <paramref name="options"/>.</summary>
    public static StemSplitterHost Create(HostOptions options)
    {
        var services = new ServiceCollection();
        Register(services, options);
        return new StemSplitterHost(services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }), options);
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _provider.DisposeAsync();

    private static void Register(IServiceCollection services, HostOptions options)
    {
        var os = options.Platform ?? CurrentPlatform();

        // Paths: the same code in tests and production; tests just point the roots at a temp folder.
        var env = options.Environment ?? AppPathsEnvironment.FromCurrentProcess() with { Os = os };
        if (options.LibraryRoot is not null || options.SharedLibraryRoot is not null || options.DataRoot is not null)
        {
            var inner = env.GetEnvironmentVariable;
            env = env with
            {
                GetEnvironmentVariable = name => name switch
                {
                    "STEM_CACHE_DIR" when options.LibraryRoot is not null || options.SharedLibraryRoot is not null => options.LibraryRoot,
                    "STEM_LIBRARY_DIR" when options.SharedLibraryRoot is not null => options.SharedLibraryRoot,
                    "STEM_DATA_DIR" when options.DataRoot is not null => options.DataRoot,
                    _ => inner(name),
                },
            };
        }
        bool mayMove = !options.Demo && BuildSettings.MayMoveSongs(env.GetEnvironmentVariable), moves = options.MovesSongs && mayMove;
        ILibraryFiles files = OperatingSystem.IsWindows() ? new WindowsLibraryFiles() : new PortableLibraryFiles();
        var paths = new AppPaths(env, (shared, older) => LibraryPlace.Choose(shared, older, moves, files));
        services.AddSingleton<IAppPaths>(paths);
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Information));
        if (options.KeepsLog) services.AddSingleton<ILoggerProvider>(_ => new LogFile(Path.Combine(paths.LogsRoot, LogFile.FileName)));
        services.AddSingleton(_ => new RunningCommands());
        services.AddSingleton(sp => new UiWatchdog(sp.GetRequiredService<RunningCommands>().ToString, logger: sp.GetRequiredService<ILogger<UiWatchdog>>()));
        services.AddSingleton(files);
        services.AddSingleton(_ => paths.Library); // decided when first asked for, not while the window opens
        services.AddSingleton(sp => new LibrarySharing(paths.Library, os != PlatformKind.Linux, mayMove, files, sp.GetRequiredService<ILogger<LibrarySharing>>()));

        // Licensing: a no-op in v1, in every mode. Updates: the app's updater, or NoUpdates (RegisterUpdates).
        services.AddSingleton<ILicenseService, AlwaysLicensed>();

        services.AddSingleton<IProcessRunner, SystemProcessRunner>();
        services.AddSingleton<IToolLocator>(new SystemToolLocator(os));

        if (options.UseFakes) RegisterFakes(services, options);
        else RegisterPlatform(services, os);
        if (!options.UseFakes && options.FakeAudioDevice) RegisterFakeAudioDevice(services);
        if (!options.UseFakes && options.Demo) RegisterDemo(services, options);

        // One method per area, each in its own file (StemSplitterHost.<Area>.cs), so parallel milestones add their
        // registrations without editing the same file. All of them still live here, in the composition root.
        RegisterEngines(services, options, os);
        RegisterLibrary(services, options, os);
        RegisterPlayer(services, options, os);
        RegisterCommands(services, options, os);
        RegisterLive(services, options, os);
        RegisterUpdates(services, options, os);
        RegisterLocalApi(services, options, os, env);
    }

    private static void RegisterFakes(IServiceCollection services, HostOptions options)
    {
        var clock = new ManualClock();
        services.AddSingleton(clock);
        services.AddSingleton<IClock>(clock);
        services.AddSingleton<FakeAudioEngine>(_ => new FakeAudioEngine(clock));
        services.AddSingleton<IAudioEngine>(sp => sp.GetRequiredService<FakeAudioEngine>());
        if (options.FakeCaptureSources)
        {
            services.AddSingleton<FakeCaptureProvider>(_ => new FakeCaptureProvider(clock));
            services.AddSingleton<ICaptureProvider>(sp => sp.GetRequiredService<FakeCaptureProvider>());
        }
        else services.AddSingleton<ICaptureProvider>(new UnsupportedCaptureProvider("Capture is switched off in tests."));
        services.AddSingleton<IPermissions>(new UnsupportedPermissions("Permission prompts are switched off in tests."));
        services.AddSingleton<IShellIntegration>(new UnsupportedShellIntegration("The file manager and browser are switched off in tests."));
        services.AddSingleton<IAppRelauncher>(options.Relauncher ?? new UnsupportedAppRelauncher("Restarting the app is switched off in tests."));
        services.AddSingleton<IWindowModel>(_ => new FakeWindowModel());
        // Tests that decode do it with ffmpeg (or a fake one) unless they build the built-in decoder themselves.
        services.AddSingleton<IPlatformDecoder>(new UnsupportedPlatformDecoder("The built-in decoder is switched off in tests."));
        services.AddSingleton<IPlatformEncoder>(new UnsupportedPlatformEncoder("The built-in AAC encoder is switched off in tests."));
        services.AddSingleton<IAppIcons>(new UnsupportedAppIcons("App icons are switched off in tests."));
    }

    /// <summary>Slow tests: the real seams, but the audio device is a <see cref="FakeAudioEngine"/> the test drives by moving a <see cref="ManualClock"/>.</summary>
    private static void RegisterFakeAudioDevice(IServiceCollection services)
    {
        var clock = new ManualClock();
        services.AddSingleton(clock); // not the IClock: the rest of the host keeps the real one
        services.AddSingleton<FakeAudioEngine>(_ => new FakeAudioEngine(clock));
        services.AddSingleton<IAudioEngine>(sp => sp.GetRequiredService<FakeAudioEngine>()); // the later registration wins
    }

    /// <summary>
    /// The demo mode (<see cref="HostOptions.Demo"/>): a silent audio device on real time, apps to capture that play a
    /// song, and permissions that are granted. The later registrations win over the platform's.
    /// </summary>
    private static void RegisterDemo(IServiceCollection services, HostOptions options)
    {
        var clock = new SystemClock();
        services.AddSingleton(sp => new FakeAudioEngine(clock)
        {
            OutputDevices = [new AudioDevice("demo-out", "Studio Display Speakers", DeviceKind.Output, true)],
            InputDevices =
            [
                new AudioDevice("Scarlett 2i2 USB", "Scarlett 2i2 USB", DeviceKind.Input, false),
                new AudioDevice("demo-mic", "MacBook Pro Microphone", DeviceKind.Input, true),
            ],
            RecordTapLimitFrames = 44100 * 10,
        });
        services.AddSingleton<IAudioEngine>(sp => sp.GetRequiredService<FakeAudioEngine>());
        services.AddSingleton(sp => new DemoSong(options.DemoAudio, sp.GetRequiredService<StemLibrary>()));
        services.AddSingleton<ICaptureProvider>(sp => new DemoCaptureProvider(
            DemoMode.Targets,
            () => sp.GetRequiredService<IAudioDecoder>().Decode(sp.GetRequiredService<DemoSong>().Require().Path).ToInterleaved(),
            clock));
        services.AddSingleton<IPermissions>(new GrantedPermissions());
        services.AddSingleton<IAppIcons>(new DemoAppIcons());
    }

    private static void RegisterPlatform(IServiceCollection services, PlatformKind os)
    {
        services.AddSingleton<IClock, SystemClock>();
        switch (os)
        {
            case PlatformKind.MacOS:
                services.AddSingleton<IAudioEngine, MacAudioEngine>();
                services.AddSingleton<ICaptureProvider, MacCaptureProvider>();
                services.AddSingleton<IPermissions, MacPermissions>();
                services.AddSingleton<IShellIntegration, MacShellIntegration>();
                services.AddSingleton<IAppRelauncher>(new MacAppRelauncher());
                services.AddSingleton<IPlatformDecoder>(new ShimPlatformDecoder(PlatformKind.MacOS));
                services.AddSingleton<IPlatformEncoder>(new ShimPlatformEncoder(PlatformKind.MacOS));
                services.AddSingleton<IAppIcons, MacAppIcons>();
                break;
            case PlatformKind.Windows:
                services.AddSingleton<IAudioEngine, WindowsAudioEngine>();
                services.AddSingleton<ICaptureProvider, WindowsCaptureProvider>();
                services.AddSingleton<IPermissions, WindowsPermissions>();
                services.AddSingleton<IShellIntegration, WindowsShellIntegration>();
                services.AddSingleton<IAppRelauncher>(new WindowsAppRelauncher());
                services.AddSingleton<IPlatformDecoder>(new ShimPlatformDecoder(PlatformKind.Windows));
                services.AddSingleton<IPlatformEncoder>(new ShimPlatformEncoder(PlatformKind.Windows));
                services.AddSingleton<IAppIcons, WindowsAppIcons>();
                break;
            default:
                services.AddSingleton<IAudioEngine, LinuxAudioEngine>();
                services.AddSingleton<ICaptureProvider, LinuxCaptureProvider>();
                services.AddSingleton<IPermissions, LinuxPermissions>();
                services.AddSingleton<IShellIntegration, LinuxShellIntegration>();
                services.AddSingleton<IAppRelauncher>(new UnsupportedAppRelauncher("The Linux app does not restart itself."));
                services.AddSingleton<IPlatformDecoder>(new ShimPlatformDecoder(PlatformKind.Linux));
                services.AddSingleton<IPlatformEncoder>(new ShimPlatformEncoder(PlatformKind.Linux));
                services.AddSingleton<IAppIcons>(new UnsupportedAppIcons(CoreText.Get("Icons.NoneOnLinux")));
                break;
        }
    }

    private static PlatformKind CurrentPlatform() =>
        OperatingSystem.IsWindows() ? PlatformKind.Windows
        : OperatingSystem.IsMacOS() ? PlatformKind.MacOS
        : PlatformKind.Linux;
}
