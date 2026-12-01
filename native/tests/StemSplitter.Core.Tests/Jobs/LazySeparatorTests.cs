#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Engine;
using StemSplitter.Core.Jobs;
using StemSplitter.Core.Library;

namespace StemSplitter.Core.Tests;

/// <summary>
/// The separator (and so the model) is created by the first job that needs it. A host with no model installed still
/// lists, opens and plays tracks that are already separated; a job that needs the model fails with the reason.
/// </summary>
public class LazySeparatorTests : IDisposable
{
    private const string Reason = "The htdemucs model is not installed.";

    private readonly TempDir _temp = new("stem-lazy");
    private readonly StemLibrary _library;
    private readonly FakeDecoder _decoder = new();
    private readonly EventLog _log = new();
    private int _created;
    private bool _modelInstalled;
    private JobManager? _manager;

    public LazySeparatorTests() => _library = new StemLibrary(_temp.Combine("lib"));

    public void Dispose()
    {
        _manager?.Dispose();
        _library.Dispose();
        _temp.Dispose();
    }

    private JobManager Manager(bool fallbackId = true)
    {
        _manager = new JobManager(
            _library,
            () =>
            {
                Interlocked.Increment(ref _created);
                if (!_modelInstalled) throw new EngineException(Reason);
                return new FakeSeparator();
            },
            _decoder,
            new JobManagerOptions { ChunkSamples = 1000, FallbackModelId = fallbackId ? "htdemucs" : null });
        _manager.Subscribe(null, _log.Add);
        _manager.Start();
        return _manager;
    }

    private string Source(int seed, long length) =>
        LibraryKit.WriteSource(_temp.Path, $"track-{seed}.bin", FakeDecoder.Content(seed, length));

    [Fact]
    public void Nothing_loads_until_a_job_needs_the_model()
    {
        var jobs = Manager();
        Assert.Equal(0, _created);
        Assert.Equal(JobState.Unknown, jobs.Status("htdemucs-nothing").State);

        _modelInstalled = true;
        var info = jobs.Submit(Source(1, 2500));
        Assert.Equal(1, _created);
        Assert.True(jobs.WaitIdle(TimeSpan.FromSeconds(20)));
        jobs.FlushEvents();
        _log.WaitForDone(info.Id);

        jobs.Submit(Source(2, 2500));
        Assert.Equal(1, _created); // one separator, kept
    }

    [Fact]
    public void A_submit_with_no_model_fails_with_the_reason_as_an_error_event_for_that_track_and_the_manager_goes_on()
    {
        var jobs = Manager();
        string source = Source(1, 2500);
        string id = StemLibrary.TrackIdForFile(source, "htdemucs");

        var ex = Assert.Throws<EngineException>(() => jobs.Submit(source));
        Assert.Equal(Reason, ex.Message);
        Assert.True(jobs.FlushEvents(TimeSpan.FromSeconds(10)));
        var error = Assert.Single(_log.For(id));
        Assert.Equal(JobEventType.Error, error.Type);
        Assert.Equal(Reason, error.Message);
        Assert.Equal(new JobStatus(JobState.Error, Reason), jobs.Status(id));
        Assert.False(_library.Has(id)); // nothing half made

        // Installing the model later is enough: the same file now works, with no restart.
        _modelInstalled = true;
        var info = jobs.Submit(source);
        Assert.Equal(id, info.Id);
        Assert.True(jobs.WaitIdle(TimeSpan.FromSeconds(20)));
        jobs.FlushEvents();
        _log.WaitForDone(id);
    }

    [Fact]
    public void A_track_that_is_already_separated_opens_with_no_model()
    {
        _modelInstalled = true;
        var jobs = Manager();
        string source = Source(1, 2500);
        var first = jobs.Submit(source);
        Assert.True(jobs.WaitIdle(TimeSpan.FromSeconds(20)));
        jobs.FlushEvents();
        jobs.Dispose();

        // A new host on the same library, and the model is gone.
        _modelInstalled = false;
        _created = 0;
        var again = Manager();
        var info = again.Submit(source);
        Assert.Equal(first.Id, info.Id);
        Assert.True(info.Complete);
        int asked = _created;
        Assert.Equal(first.Id, again.Resume(first.Id).Id);
        Assert.Equal(asked, _created); // opening by id never needs the model
    }

    [Fact]
    public void Resuming_an_unfinished_track_with_no_model_fails_that_track_only()
    {
        _modelInstalled = true;
        var jobs = Manager();
        string source = Source(1, 2500);
        var info = jobs.Submit(source);
        Assert.True(jobs.WaitIdle(TimeSpan.FromSeconds(20)));
        jobs.Dispose();
        _library.Delete(info.Id);

        // An unfinished track from an earlier run: one chunk of three.
        var path = Source(2, 2500);
        string id = StemLibrary.TrackIdForFile(path, "htdemucs");
        _library.CreateTrack(LibraryKit.Track(id, path, 2500, 1000));
        var (start, end) = _library.ChunkBounds(id, 0);
        _library.WriteChunk(id, 0, LibraryKit.Stems(2, start, (int)(end - start), 2));
        _library.ReleaseWriter(id);

        _modelInstalled = false;
        var again = Manager();
        again.Resume(id);
        Assert.True(again.WaitIdle(TimeSpan.FromSeconds(20)));
        Assert.True(again.FlushEvents(TimeSpan.FromSeconds(10)));
        var error = Assert.Single(_log.For(id), e => e.Type == JobEventType.Error);
        Assert.Equal(Reason, error.Message);
        Assert.Equal(JobState.Error, again.Status(id).State);
        Assert.False(_library.HoldsWriter(id)); // the failed job let go of the track
    }

    [Fact]
    public void Without_a_fallback_id_a_submit_with_no_model_just_throws()
    {
        var jobs = Manager(fallbackId: false);
        var ex = Assert.Throws<EngineException>(() => jobs.Submit(Source(1, 2500)));
        Assert.Equal(Reason, ex.Message);
        Assert.Empty(_log.All);
    }
}
