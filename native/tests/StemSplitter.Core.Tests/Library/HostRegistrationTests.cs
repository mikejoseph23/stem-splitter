using StemSplitter.Core.Audio;
using StemSplitter.Core.Jobs;
using StemSplitter.Core.Library;
using StemSplitter.Core.Platform;
using StemSplitter.Hosting;

namespace StemSplitter.Core.Tests;

/// <summary>The M7 services are in the composition root and nowhere else.</summary>
public class HostRegistrationTests : IDisposable
{
    private readonly TempDir _temp = new("stem-host-lib");

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task The_library_decoder_and_job_manager_come_from_the_host()
    {
        await using var host = StemSplitterHost.Create(HostOptions.ForTests(_temp.Path));

        var library = host.Get<StemLibrary>();
        Assert.Equal(host.Get<IAppPaths>().LibraryRoot, library.Root);
        Assert.StartsWith(_temp.Path, library.Root);
        Assert.Same(library, host.Get<StemLibrary>());

        Assert.IsType<ConfiguredAudioDecoder>(host.Get<IAudioDecoder>());
        Assert.NotNull(host.Get<TrackTagReader>());
        Assert.NotNull(host.Get<FfmpegProbe>());
        Assert.NotNull(host.Get<FfmpegEncoder>());

        var jobs = host.Get<JobManager>();
        Assert.Same(jobs, host.Get<IJobManager>());
        Assert.Null(jobs.ActiveTrack); // resolving it does not start the worker or touch the library
        Assert.Empty(library.List());
    }

    [Fact]
    public async Task A_host_can_separate_a_track_end_to_end_with_the_fake_model()
    {
        // The fake model plus a stand-in decoder, built from the same pieces the host registers.
        await using var host = StemSplitterHost.Create(HostOptions.ForTests(_temp.Path));
        var library = host.Get<StemLibrary>();
        using var jobs = new JobManager(library, host.Get<StemSplitter.Core.Engine.ISeparator>(), new FakeDecoder(), new JobManagerOptions { ChunkSamples = 1000 });
        var source = LibraryKit.WriteSource(_temp.Path, "song.bin", FakeDecoder.Content(1, 2500));
        jobs.Submit(source);
        jobs.Start();
        Assert.True(jobs.WaitIdle(TimeSpan.FromSeconds(30)));

        var id = StemLibrary.TrackIdForFile(source, "htdemucs");
        Assert.True(library.Info(id).Complete);
        Assert.Equal(4, library.Info(id).Sources.Count); // the host's separator is the four-stem fake
    }
}
