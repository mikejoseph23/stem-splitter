#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Collections.Concurrent;
using StemSplitter.Core.Jobs;
using StemSplitter.Core.Library;
using StemSplitter.Core.LocalApi;
using SongState = StemSplitter.Core.LocalApi.SongState;

namespace StemSplitter.Core.Tests.LocalApi;

/// <summary>The local API's side of the real library and worker, with a scripted separator that waits when told to.</summary>
public sealed class LibrarySongSplitterTests : IDisposable
{
    private const string App = "pmo", Other = "pmo.dev";
    private static readonly StemLibraryOptions Shared = new() { Layout = LibraryLayout.Shared, DeleteGrace = TimeSpan.FromMilliseconds(50) };

    private readonly JobRig _rig = new(library: Shared);
    private readonly LibrarySongSplitter _songs;
    private readonly ConcurrentQueue<(string Asker, SongProgress Progress)> _told = new();
    private ApiReason? _engine;

    public LibrarySongSplitterTests()
    {
        _songs = new LibrarySongSplitter(() => _rig.Library, () => _rig.Manager, () => _engine);
        _songs.Progress += (asker, p) => _told.Enqueue((asker, p));
    }

    public void Dispose()
    {
        _songs.Dispose();
        _rig.Dispose();
    }

    private string Added(int seed, long length = 3000)
    {
        string source = _rig.Source(seed, length), id = _rig.IdOf(source);
        _rig.Library.AddSong(new NewSong(id, source, $"Song {seed}"));
        return id;
    }

    private SongProgress Ask(string id, string asker = App) => _songs.RequestAsync(asker, id, CancellationToken.None).Result;
    private SongProgress Cancel(string id, string asker = App) => _songs.CancelAsync(asker, id, CancellationToken.None).Result;
    private ApiReason Refused(string id) => Assert.Throws<ApiRefusedException>(() => { _songs.RequestAsync(App, id, CancellationToken.None).GetAwaiter().GetResult(); }).Reason;
    private List<SongProgress> Told(string asker = App) => _told.Where(t => t.Asker == asker).Select(t => t.Progress).ToList();

    private static void Until(Func<bool> met, string what) => Assert.True(SpinWait.SpinUntil(met, TimeSpan.FromSeconds(20)), "never happened: " + what);

    [Fact]
    public void A_request_is_told_to_its_app_until_the_song_is_done()
    {
        string id = Added(1), second = Added(2);
        Assert.Equal(new SongProgress(id, SongState.Splitting, 0, 0), Ask(id));
        Assert.Equal(new SongProgress(second, SongState.Queued, 0, 0, Position: 1), Ask(second));
        Assert.Equal([id, second], _songs.QueueOf(App).Select(p => p.Song));
        Assert.Empty(_songs.QueueOf(Other));
        _rig.Manager.Start();
        _rig.WaitIdle();
        foreach (string song in new[] { id, second })
        {
            var told = Told().Where(p => p.Song == song).ToList();
            Assert.Equal(new SongProgress(song, SongState.Done, 3, 3), told[^1]);
            Assert.Single(told, p => p.State == SongState.Done); // the end, once, though the worker no longer knows who asked
        }
        Assert.Empty(Told(Other));
        Assert.Empty(_songs.QueueOf(App));
        Assert.Equal(new SongProgress(id, SongState.Done, 3, 3), Ask(id));
    }

    [Fact]
    public void Songs_that_could_not_be_moved_are_not_available_not_even_a_finished_one()
    {
        using var rig = new JobRig(); // the older, plain folder
        string source = rig.Source(1, 3000), id = rig.IdOf(source);
        rig.Library.AddSong(new NewSong(id, source, "Old"));
        rig.Manager.RequestSplit(id, "person");
        rig.Manager.Start();
        rig.WaitIdle();
        Assert.True(rig.Library.Info(id).Complete);
        using var songs = new LibrarySongSplitter(() => rig.Library, () => rig.Manager, () => null);
        Assert.Equal(ApiReason.LibraryUnavailable, songs.NotReady);
        Assert.Equal(ApiReason.LibraryUnavailable, Assert.Throws<ApiRefusedException>(() => { songs.RequestAsync(App, id, CancellationToken.None).GetAwaiter().GetResult(); }).Reason);
    }

    [Fact]
    public void Cancel_takes_back_one_apps_request_and_the_song_goes_on_for_the_other_and_for_the_person()
    {
        string source = _rig.Source(1, 3000), id = Added(1);
        var gate = _rig.Separator.Arm();
        _rig.Manager.Start();
        Ask(id);
        Ask(id, Other);
        gate.WaitEntered();
        Assert.Equal(SongState.Splitting, Cancel(id).State);
        int before = Told().Count;
        _rig.Manager.Submit(source); // the person opens it too
        Assert.Equal(SongState.Splitting, Cancel(id, Other).State);
        gate.Open();
        _rig.WaitIdle();
        Assert.True(_rig.Library.IsComplete(id));
        Assert.Equal(before, Told().Count);
        Assert.DoesNotContain(Told(), p => p.State == SongState.Done);
    }

    [Fact]
    public void Cancel_by_the_last_one_stops_the_song_keeps_its_chunks_and_a_new_request_goes_on_from_there()
    {
        string id = Added(1);
        var reached = new SemaphoreSlim(0);
        var go = new SemaphoreSlim(0);
        _rig.Separator.OnChunk = (_, index) => { if (index == 1 && go.CurrentCount == 0) { reached.Release(); go.Wait(TimeSpan.FromSeconds(20)); } };
        _rig.Manager.Start();
        Ask(id);
        Assert.True(reached.Wait(TimeSpan.FromSeconds(20)));
        Assert.Equal(new SongProgress(id, SongState.Stopped, 1, 3), Cancel(id));
        Assert.Equal(SongState.Stopped, Told()[^1].State); // the app's other connections hear it
        Assert.Equal(SongState.Stopped, Cancel(id).State); // safe to repeat
        go.Release(2);
        _rig.WaitIdle();
        Assert.False(_rig.Library.IsComplete(id));
        Assert.Single(Told(), p => p.State == SongState.Stopped);

        Ask(id);
        _rig.WaitIdle();
        Assert.Equal(new SongProgress(id, SongState.Done, 3, 3), Told()[^1]);
        Assert.Single(_rig.Order, o => o.Index == 0); // the first chunk was not made again
    }

    [Fact]
    public void A_deleted_song_ends_as_not_found()
    {
        string id = Added(1);
        var gate = _rig.Separator.Arm();
        _rig.Manager.Start();
        Ask(id);
        gate.WaitEntered();
        File.WriteAllBytes(Path.Combine(_rig.Library.SongFolder(id), "deleted"), []); // as another app does it
        gate.Open();
        _rig.WaitIdle();
        Assert.Equal(new SongProgress(id, SongState.Failed, 0, 0, Problem: ApiReason.SongNotFound), Told()[^1]);
        Assert.Equal(ApiReason.SongNotFound, Refused(id));
        Assert.Throws<ApiRefusedException>(() => { _songs.CancelAsync(App, id, CancellationToken.None).GetAwaiter().GetResult(); });
    }

    [Fact]
    public void A_file_that_is_not_audio_fails_and_asking_again_tries_again()
    {
        string source = LibraryKit.WriteSource(_rig.Temp.Path, "x.bin", "bad"), id = _rig.IdOf(source);
        _rig.Library.AddSong(new NewSong(id, source, "Not a song"));
        _rig.Manager.Start();
        for (int i = 0; i < 2; i++)
        {
            Ask(id);
            _rig.WaitIdle();
            Assert.Equal(new SongProgress(id, SongState.Failed, 0, 0, Problem: ApiReason.CannotReadAudio), Told()[^1]);
        }
        Assert.Equal(2, Told().Count(p => p.State == SongState.Failed));
    }

    [Fact]
    public void Nothing_new_is_taken_on_while_the_app_is_busy_but_what_is_there_is_answered()
    {
        string done = Added(1), queued = Added(2), fresh = Added(3);
        _rig.Manager.Start();
        Ask(done);
        _rig.WaitIdle();
        using (_rig.Manager.Pause())
        {
            Assert.Equal(ApiReason.LiveBusy, _songs.NotReady);
            Assert.Equal(ApiReason.LiveBusy, Refused(fresh));
            Assert.Equal(SongState.Done, Ask(done).State);
        }
        Assert.Null(_songs.NotReady);
        _engine = ApiReason.ModelMissing;
        Assert.Equal(ApiReason.ModelMissing, Refused(queued));
        Assert.Equal(SongState.Done, Ask(done).State);
        _engine = ApiReason.Starting;
        Assert.Equal(ApiReason.Starting, Refused(done));
    }

    [Fact]
    public void What_the_library_refuses_has_its_reason()
    {
        string id = Added(1);
        Assert.Equal(ApiReason.SongNotFound, Refused("0123456789abcdef-htdemucs"));
        File.Delete(Directory.GetFiles(_rig.Library.SongFolder(id), "source.*").Single());
        Assert.Equal(ApiReason.NoSource, Refused(id));
        string empty = Path.Combine(_rig.Root, "songs", "00112233445566ff-htdemucs");
        Directory.CreateDirectory(empty);
        Assert.Equal(ApiReason.SongNotFound, Refused("00112233445566ff-htdemucs"));

        void Library(string json) { File.WriteAllText(Path.Combine(_rig.Root, "library.json"), json); }
        Library("""{"library_format":4,"min_reader":4,"min_writer":4}""");
        Assert.Equal((ApiReason.LibraryTooNew, ApiReason.LibraryTooNew), (_songs.NotReady, Refused(id)));
        Library("""{"library_format":4,"min_reader":3,"min_writer":4, "x":1}""");
        Assert.Equal(ApiReason.LibraryTooNew, _songs.NotReady);
        Library("not json at all");
        Assert.Equal((ApiReason.LibraryUnavailable, ApiReason.LibraryUnavailable), (_songs.NotReady, Refused(id)));
        Library("""{"library_format":3,"min_reader":3,"min_writer":3}""");
        Assert.Null(_songs.NotReady);
    }

    [Fact]
    public void A_song_another_program_is_splitting_is_followed_at_once_and_goes_on_after_a_cancel()
    {
        string busy = Added(1), id = Added(2);
        var gate = _rig.Separator.Arm();
        _rig.Manager.Start();
        Ask(busy, Other);
        gate.WaitEntered(); // this worker has its hands full
        using var theirs = new StemLibrary(_rig.Root, Shared);
        Assert.True(theirs.AcquireWriter(id));
        Assert.Equal(SongState.Splitting, Ask(id).State);
        theirs.CreateTrack(new NewTrack(id, "Song 2", "htdemucs", LibraryKit.Sources, 3000, theirs.SourcePath(id), 1000));
        theirs.WriteChunk(id, 0, new float[LibraryKit.Sources.Length * 2 * 1000]);
        Until(() => Told().Any(p => p is { Ready: 1, Total: 3 }), "the other program's chunk is told");
        Assert.Equal(SongState.Splitting, Cancel(id).State);
        Ask(id);
        for (int i = 1; i < 3; i++) theirs.WriteChunk(id, i, new float[LibraryKit.Sources.Length * 2 * 1000]);
        Until(() => Told()[^1] == new SongProgress(id, SongState.Done, 3, 3), "the other program's end is told");
        gate.Open();
        _rig.WaitIdle();
    }

    [Theory]
    [InlineData(SplitFailureKind.CannotReadAudio, null, ApiReason.CannotReadAudio)]
    [InlineData(SplitFailureKind.DiskFull, null, ApiReason.DiskFull)]
    [InlineData(SplitFailureKind.ModelUnavailable, null, ApiReason.ModelMissing)]
    [InlineData(SplitFailureKind.Other, null, ApiReason.Internal)]
    [InlineData(SplitFailureKind.Library, null, ApiReason.LibraryUnavailable)] // no right to write
    [InlineData(SplitFailureKind.Library, LibraryProblem.ReadOnly, ApiReason.LibraryTooNew)]
    [InlineData(SplitFailureKind.Library, LibraryProblem.TooNew, ApiReason.LibraryTooNew)]
    [InlineData(SplitFailureKind.Library, LibraryProblem.NewerSong, ApiReason.LibraryTooNew)]
    [InlineData(SplitFailureKind.Library, LibraryProblem.UnknownDecoder, ApiReason.LibraryTooNew)]
    [InlineData(SplitFailureKind.Library, LibraryProblem.Unreadable, ApiReason.LibraryUnavailable)]
    [InlineData(SplitFailureKind.Library, LibraryProblem.DiskFull, ApiReason.DiskFull)]
    [InlineData(SplitFailureKind.Library, LibraryProblem.BeingDeleted, ApiReason.SongNotFound)]
    [InlineData(SplitFailureKind.Library, LibraryProblem.NoOriginal, ApiReason.NoSource)]
    [InlineData(SplitFailureKind.Library, LibraryProblem.OtherModel, ApiReason.Internal)]
    public void Every_failure_has_a_word(SplitFailureKind kind, LibraryProblem? problem, ApiReason expected) =>
        Assert.Equal(expected, LibrarySongSplitter.ReasonOf(new SplitFailure(kind, "", problem)));
}
