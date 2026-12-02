using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Jobs;
using StemSplitter.Core.Library;
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;

namespace StemSplitter.Hosting;

public sealed partial class StemSplitterHost
{
    // M7: the library, decode and the job manager.
    // Register here and nowhere else. Constructor injection only.
    private static void RegisterLibrary(IServiceCollection services, HostOptions options, PlatformKind os)
    {
        // The library lives where IAppPaths says (STEM_CACHE_DIR, or the per-OS default shared with the web version).
        services.AddSingleton(new StemLibraryOptions());
        services.AddSingleton(sp => new StemLibrary(
            sp.GetRequiredService<IAppPaths>().LibraryRoot,
            sp.GetRequiredService<StemLibraryOptions>(),
            sp.GetRequiredService<IClock>(),
            sp.GetRequiredService<ILogger<StemLibrary>>()));

        // Decode, tags and MP3 export all run the user's ffmpeg as a separate program.
        services.AddSingleton<IAudioDecoder, FfmpegDecoder>();
        services.AddSingleton<FfmpegProbe>();
        services.AddSingleton<FfmpegEncoder>();

        // One worker. It does not start until something calls JobManager.Start(), so resolving it is cheap. The
        // separator (and with it the model) is resolved by the first job that needs it, so a host with no model installed
        // still lists, opens and plays tracks that are already separated; a job that needs the model fails with the reason.
        services.AddSingleton(sp => new JobManagerOptions
        {
            FallbackModelId = DefaultManifest.DefaultModelId,
            // A file opened with no title is named from its tags, as the web version does.
            TitleOf = path => sp.GetRequiredService<FfmpegProbe>().TrackLabel(path, Path.GetFileName(path)),
        });
        services.AddSingleton(sp => new JobManager(
            sp.GetRequiredService<StemLibrary>(),
            () => sp.GetRequiredService<ISeparator>(),
            sp.GetRequiredService<IAudioDecoder>(),
            sp.GetRequiredService<JobManagerOptions>(),
            sp.GetRequiredService<ILogger<JobManager>>()));
        services.AddSingleton<IJobManager>(sp => sp.GetRequiredService<JobManager>());
    }
}
