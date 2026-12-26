using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Jobs;
using StemSplitter.Core.Library;
using StemSplitter.Core.LocalApi;
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Core.Settings;

namespace StemSplitter.Hosting;

public sealed partial class StemSplitterHost
{
    // M7: the library, decode and the job manager.
    // Register here and nowhere else. Constructor injection only.
    private static void RegisterLibrary(IServiceCollection services, HostOptions options, PlatformKind os)
    {
        // The library lives where IAppPaths says: STEM_CACHE_DIR (a plain folder), STEM_LIBRARY_DIR (a format 3 library), or
        // what LibraryPlace chose of the two usual folders.
        services.AddSingleton(sp =>
        {
            var place = sp.GetRequiredService<LibraryPlace>();
            return new StemLibraryOptions
            {
                Layout = place.IsShared ? LibraryLayout.Shared : LibraryLayout.Plain,
                OtherSongs = place.OtherSongs,
                PlaceProblem = place.Problem,
            };
        });
        services.AddSingleton(sp => new LibraryMover(
            sp.GetRequiredService<LibraryPlace>(),
            sp.GetRequiredService<ILibraryFiles>(),
            sp.GetRequiredService<IClock>(),
            sp.GetRequiredService<ILogger<LibraryMover>>()));
        // Sharing with Play Music Online is turned on by the person; the songs move when the app has started again.
        services.AddSingleton(sp => new SharingRestart(
            sp.GetRequiredService<LibrarySharing>(),
            sp.GetRequiredService<IAppRelauncher>(),
            () => IsBusy(sp),
            logger: sp.GetRequiredService<ILogger<SharingRestart>>()));
        services.AddSingleton(sp => new StemLibrary(
            sp.GetRequiredService<IAppPaths>().LibraryRoot,
            sp.GetRequiredService<StemLibraryOptions>(),
            sp.GetRequiredService<IClock>(),
            sp.GetRequiredService<ILogger<StemLibrary>>(),
            sp.GetRequiredService<ILibraryFiles>()));

        // Decode and tags: the built-in decoder (the OS's own) or the user's ffmpeg, by the "decoder" setting, read at every
        // decode. MP3 export is only ever ffmpeg, run as a separate program.
        services.AddSingleton<FfmpegDecoder>();
        services.AddSingleton<BuiltInAudioDecoder>();
        services.AddSingleton<IAudioDecoder>(sp => new ConfiguredAudioDecoder(
            () => sp.GetRequiredService<SettingsStore>().Decoder,
            sp.GetRequiredService<BuiltInAudioDecoder>(),
            sp.GetRequiredService<FfmpegDecoder>(),
            sp.GetRequiredService<IToolLocator>(),
            sp.GetRequiredService<IPlatformDecoder>()));
        services.AddSingleton<FfmpegProbe>();
        services.AddSingleton(sp => new TrackTagReader(
            () => sp.GetRequiredService<SettingsStore>().Decoder,
            sp.GetRequiredService<IPlatformDecoder>(),
            sp.GetRequiredService<FfmpegProbe>(),
            sp.GetRequiredService<IToolLocator>()));
        services.AddSingleton<FfmpegEncoder>();

        // One worker. It does not start until something calls JobManager.Start(), so resolving it is cheap. The
        // separator (and with it the model) is resolved by the first job that needs it, so a host with no model installed
        // still lists, opens and plays tracks that are already separated; a job that needs the model fails with the reason.
        services.AddSingleton(sp => new JobManagerOptions
        {
            FallbackModelId = DefaultManifest.DefaultModelId,
            // A file opened with no title is named from its tags, as the web version does.
            TitleOf = path => sp.GetRequiredService<TrackTagReader>().TrackLabel(path, Path.GetFileName(path)),
            TagsOf = path => sp.GetRequiredService<TrackTagReader>().ReadTags(path),
        });
        services.AddSingleton(sp => new JobManager(
            sp.GetRequiredService<StemLibrary>(),
            () => sp.GetRequiredService<ISeparator>(),
            sp.GetRequiredService<IAudioDecoder>(),
            sp.GetRequiredService<JobManagerOptions>(),
            sp.GetRequiredService<ILogger<JobManager>>()));
        services.AddSingleton<IJobManager>(sp => sp.GetRequiredService<JobManager>());
        services.AddSingleton<ISplitRequests>(sp => sp.GetRequiredService<JobManager>());
    }

    /// <summary>True while a restart would interrupt something: sound, a split, a recording, an export, a question that waits.</summary>
    private static bool IsBusy(IServiceProvider sp)
    {
        if (sp.GetRequiredService<LocalCommandBus>().IsWorking || sp.GetRequiredService<ApprovalDesk>().IsAsking) return true;
        if (sp.GetRequiredService<JobManager>().SplitQueue().Count > 0) return true;
        var now = sp.GetRequiredService<IPlayer>().Current;
        return now.Status is PlayerStatus.Loading or PlayerStatus.Splitting or PlayerStatus.Playing or PlayerStatus.Buffering
            || now.Live is not null || now.Mode == PlayerMode.Live || now.Recording.Active || now.Monitor.On;
    }
}
