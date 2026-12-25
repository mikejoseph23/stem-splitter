#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Collections.Concurrent;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Jobs;
using StemSplitter.Core.Library;

namespace StemSplitter.Core.Tests;

/// <summary>Splitting songs already in the library for somebody else (<see cref="ISplitRequests"/>), and the jobs in a format 3 library.</summary>
public class SplitRequestTests : IDisposable
{
    private static readonly StemLibraryOptions Shared = new() { Layout = LibraryLayout.Shared, DeleteGrace = TimeSpan.FromMilliseconds(50) };
    private readonly JobRig _rig = new(library: Shared);

    public void Dispose() => _rig.Dispose();

    private string Added(int seed, long length = 3000)
    {
        string source = _rig.Source(seed, length), id = _rig.IdOf(source);
        _rig.Library.AddSong(new NewSong(id, source, $"Song {seed}", "Band"));
        return id;
    }

    private void Wait(Func<bool> done, string what) => new PlayerWait(done, what).Run();

    private sealed record PlayerWait(Func<bool> Done, string What)
    {
        public void Run()
        {
            for (var end = DateTime.UtcNow.AddSeconds(20); !Done(); Thread.Sleep(5))
                if (DateTime.UtcNow > end) throw new TimeoutException(What);
        }
    }

    [Fact]
    public void A_file_opened_here_is_added_with_its_title_and_artist_and_split()
    {
        using var manager = new JobManager(_rig.Library, _rig.Separator, _rig.Decoder, new JobManagerOptions { ChunkSamples = 1000, TagsOf = _ => new TrackTags("Song", "Band") });
        manager.Start();
        var info = manager.Submit(_rig.Source(1, 3000));
        Assert.Equal("Band - Song", info.Title);
        Assert.True(manager.WaitIdle(TimeSpan.FromSeconds(20)));
        var song = _rig.Library.FindSong(info.Id)!;
        Assert.Equal((SongState.Split, "Song", "Band", "track-1-3000.bin"), (song.State, song.Title, song.Artist, song.SourceName));
        Assert.Single(_rig.Library.List());
        manager.Submit(_rig.Source(2, 10), title: "Given");
        Assert.True(manager.WaitIdle(TimeSpan.FromSeconds(20)));
    }

    [Fact]
    public void Opening_a_finished_songs_file_again_puts_its_missing_original_back()
    {
        string source = _rig.Source(1, 3000);
        _rig.Manager.Start();
        string id = _rig.Manager.Submit(source, title: "Mine").Id;
        _rig.WaitIdle();
        string folder = _rig.Library.SongFolder(id), original = _rig.Library.SourcePath(id), described = File.ReadAllText(Path.Combine(folder, "song.json"));
        File.Delete(original);
        Assert.True(_rig.Manager.Submit(source, title: "Not mine").Complete);
        Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(original));
        Assert.Equal(described, File.ReadAllText(Path.Combine(folder, "song.json")));
        Assert.Equal(3, _rig.Order.Length); // nothing was split again
    }

    [Fact]
    public void A_finished_song_opens_even_when_its_original_cannot_be_put_back()
    {
        string source = _rig.Source(1, 3000);
        _rig.Manager.Start();
        string id = _rig.Manager.Submit(source).Id;
        _rig.WaitIdle();
        string original = _rig.Library.SourcePath(id);
        File.Delete(original);
        File.WriteAllText(Path.Combine(_rig.Root, "library.json"), """{"library_format": 4, "min_reader": 3, "min_writer": 4}"""); // a newer app's now
        Assert.True(_rig.Manager.Submit(source).Complete);
        Assert.False(File.Exists(original));
    }

    [Fact]
    public void A_finished_song_opens_even_when_copying_its_original_back_fails()
    {
        string source = _rig.Source(1, 3000);
        _rig.Manager.Start();
        string id = _rig.Manager.Submit(source).Id;
        _rig.WaitIdle();
        string original = _rig.Library.SourcePath(id);
        File.Delete(original);
        File.Delete(source);
        Assert.True(_rig.Manager.Submit(source, trackId: id).Complete);
        Assert.False(File.Exists(original));
    }

    [Fact]
    public void A_request_splits_an_added_song_and_tells_its_progress()
    {
        string id = Added(1);
        var seen = new ConcurrentQueue<SplitStatus>();
        using var subscription = _rig.Manager.SubscribeSplits(seen.Enqueue);
        Assert.Equal(SplitState.None, _rig.Manager.StatusOf(id)!.State);
        var asked = _rig.Manager.RequestSplit(id, "api:1");
        Assert.Equal((0, null, "api:1"), (asked.Ready, asked.Total, Assert.Single(asked.Askers!)));
        _rig.Manager.Start();
        _rig.WaitIdle();
        var done = _rig.Manager.StatusOf(id)!;
        Assert.Equal((SplitState.Done, 3, 3), (done.State, done.Ready, done.Total));
        Assert.Equal(SplitState.Done, seen.Last().State);
        Assert.Equal("Band - Song 1", _rig.Library.Info(id).Title);
        Assert.Equal(new[] { 0, 1, 2 }, _rig.Log.Chunks(id));
        Assert.Equal(SplitState.Done, _rig.Manager.RequestSplit(id, "api:2").State);
        Assert.Empty(_rig.Manager.SplitQueue());
        Assert.Null(_rig.Manager.StatusOf("0123456789abcdef-htdemucs"));
    }

    [Fact]
    public void Requests_wait_behind_what_the_person_opens_and_go_in_the_order_they_came()
    {
        string first = Added(1), second = Added(2);
        _rig.Manager.RequestSplit(first, "a");
        _rig.Manager.RequestSplit(second, "b");
        var mine = _rig.Manager.Submit(_rig.Source(3, 2000));
        Assert.Equal(new[] { mine.Id, first, second }, _rig.Manager.SplitQueue().Select(s => s.SongId));
        Assert.Equal(new int?[] { null, 1, 2 }, _rig.Manager.SplitQueue().Select(s => s.Position));
        Assert.Equal(second, Assert.Single(_rig.Manager.SplitQueue("b")).SongId);
        Assert.Equal(mine.Id, Assert.Single(_rig.Manager.SplitQueue(JobManager.UserAsker)).SongId);
        _rig.Manager.Start();
        _rig.WaitIdle();
        Assert.Equal(new[] { 3, 3, 1, 1, 1, 2, 2, 2 }, _rig.Order.Select(o => o.Seed));
    }

    [Fact]
    public void Taking_a_request_back_stops_the_song_only_when_nobody_else_wants_it_and_keeps_what_is_ready()
    {
        string id = Added(1);
        var gate = new FakeSeparator.Gate();
        _rig.Separator.OnChunk = (_, index) => { if (index == 1) { gate.Entered.Set(); gate.Proceed.Wait(TimeSpan.FromSeconds(20)); } };
        _rig.Manager.RequestSplit(id, "a");
        _rig.Manager.RequestSplit(id, "b");
        _rig.Manager.Start();
        gate.WaitEntered();
        Assert.False(_rig.Manager.CancelSplit(id, "c"));
        Assert.True(_rig.Manager.CancelSplit(id, "a"));
        Assert.Equal((SplitState.Splitting, "b"), (_rig.Manager.StatusOf(id)!.State, Assert.Single(_rig.Manager.StatusOf(id)!.Askers!)));
        Assert.True(_rig.Manager.CancelSplit(id, "b"));
        gate.Open();
        _rig.WaitIdle();
        Assert.Equal((SplitState.Stopped, 1), (_rig.Manager.StatusOf(id)!.State, _rig.Manager.StatusOf(id)!.Ready));
        Assert.Equal(LockState.None, _rig.Library.GetLockState(id));

        _rig.Manager.RequestSplit(id, "a"); // goes on from there
        _rig.WaitIdle();
        Assert.Equal(SplitState.Done, _rig.Manager.StatusOf(id)!.State);
        Assert.Equal(1, _rig.Order.Count(o => o.Index == 0));
    }

    [Fact]
    public void A_song_both_asked_for_and_opened_goes_on_for_the_person_when_the_request_is_taken_back()
    {
        string id = Added(1);
        _rig.Manager.RequestSplit(id, "a");
        _rig.Manager.Submit(_rig.Source(1, 3000));
        Assert.True(_rig.Manager.CancelSplit(id, "a"));
        _rig.Manager.Start();
        _rig.WaitIdle();
        Assert.Equal(SplitState.Done, _rig.Manager.StatusOf(id)!.State);
    }

    [Fact]
    public void Taken_back_while_it_is_decoded_the_song_stays_as_it_was_added()
    {
        string id = Added(1);
        var decoder = new HeldDecoder();
        using var manager = new JobManager(_rig.Library, _rig.Separator, decoder, new JobManagerOptions { ChunkSamples = 1000 });
        manager.RequestSplit(id, "a");
        manager.Start();
        Assert.True(decoder.Entered.Wait(TimeSpan.FromSeconds(20)));
        Assert.Equal(SongState.Splitting, _rig.Library.FindSong(id)!.State); // locked, length not known yet
        manager.CancelSplit(id, "a");
        decoder.Proceed.Set();
        Assert.True(manager.WaitIdle(TimeSpan.FromSeconds(20)));
        Assert.Equal(new[] { "song.json", "source.bin", "used" }, Directory.GetFileSystemEntries(_rig.Library.SongFolder(id)).Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal));
        Assert.Equal(SplitState.None, manager.StatusOf(id)!.State);
    }

    private sealed class HeldDecoder : IAudioDecoder
    {
        private readonly FakeDecoder _inner = new();
        public ManualResetEventSlim Entered { get; } = new();
        public ManualResetEventSlim Proceed { get; } = new();

        public AudioBuffer Decode(string path, CancellationToken ct = default)
        {
            Entered.Set();
            Proceed.Wait(TimeSpan.FromSeconds(20), ct);
            return _inner.Decode(path, ct);
        }
    }

    [Fact]
    public void A_file_that_cannot_be_read_fails_with_the_kind_and_the_song_stays_added()
    {
        string source = LibraryKit.WriteSource(_rig.Temp.Path, "bad.bin", "bad file"), id = _rig.IdOf(source);
        _rig.Library.AddSong(new NewSong(id, source, "Bad"));
        _rig.Manager.Start();
        _rig.Manager.RequestSplit(id, "a");
        _rig.WaitIdle();
        var status = _rig.Manager.StatusOf(id)!;
        Assert.Equal((SplitState.Failed, SplitFailureKind.CannotReadAudio), (status.State, status.Failure!.Kind));
        Assert.Equal(SongState.Added, _rig.Library.FindSong(id)!.State);
    }

    [Fact]
    public void What_cannot_be_split_is_refused_at_once()
    {
        Assert.Throws<TrackNotFoundException>(() => _rig.Manager.RequestSplit("0123456789abcdef-htdemucs", "a"));
        string id = Added(1);
        File.Delete(Path.Combine(_rig.Library.SongFolder(id), "source.bin"));
        Assert.Equal(LibraryProblem.NoOriginal, Assert.Throws<SongLibraryException>(() => _rig.Manager.RequestSplit(id, "a")).Problem);

        string source = _rig.Source(2, 1000), other = StemLibrary.TrackIdForFile(source, "another");
        _rig.Library.AddSong(new NewSong(other, source, "Other model"));
        _rig.Manager.Start();
        _rig.Manager.RequestSplit(other, "a");
        _rig.WaitIdle();
        Assert.Equal(SplitFailureKind.Library, _rig.Manager.StatusOf(other)!.Failure!.Kind);
    }

    [Fact]
    public void A_song_deleted_by_another_program_during_its_split_is_dropped()
    {
        string id = Added(1);
        using var elsewhere = new StemLibrary(_rig.Root, Shared);
        var seen = new ConcurrentQueue<SplitStatus>();
        using var subscription = _rig.Manager.SubscribeSplits(seen.Enqueue);
        _rig.Separator.OnChunk = (_, index) => { if (index == 1) elsewhere.Delete(id); };
        _rig.Manager.RequestSplit(id, "a");
        _rig.Manager.Start();
        _rig.WaitIdle();
        Assert.Null(_rig.Manager.StatusOf(id));
        Assert.Equal(SplitState.None, seen.Last().State);
        Assert.Equal(new[] { 0, 1 }, _rig.Order.Select(o => o.Index));
        Wait(() => !Directory.Exists(_rig.Library.SongFolder(id)), "the folder to go");
    }

    [Fact]
    public void A_song_deleted_by_another_program_between_two_chunks_is_told_to_subscribers()
    {
        var seen = new ConcurrentQueue<SplitStatus>();
        using var subscription = _rig.Manager.SubscribeSplits(seen.Enqueue);
        string id = _rig.Manager.Submit(_rig.Source(1, 3000)).Id; // decoded and queued; the worker has not begun
        using (var elsewhere = new StemLibrary(_rig.Root, Shared)) elsewhere.Delete(id);
        _rig.Manager.Start();
        _rig.WaitIdle();
        Assert.Equal((id, SplitState.None), (seen.Last().SongId, seen.Last().State));
        Assert.Empty(_rig.Order);
    }

    [Fact]
    public void A_song_another_program_is_just_preparing_is_followed_and_taken_over_when_that_program_gives_up()
    {
        string id = Added(1);
        using var elsewhere = new StemLibrary(_rig.Root, Shared);
        Assert.True(elsewhere.AcquireWriter(id)); // it is decoding: no meta.json yet
        _rig.Manager.RequestSplit(id, "a");
        _rig.Manager.Start();
        Wait(() => _rig.Manager.IsFollowing(id), "following");
        Assert.Equal(SplitState.Splitting, _rig.Manager.StatusOf(id)!.State);
        elsewhere.ReleaseWriter(id);
        _rig.Log.WaitForDone(id);
        Assert.Equal(3, _rig.Order.Length);
    }

    /// <summary>Decodes with whichever decoder it is asked for, "built in" when it may choose.</summary>
    private sealed class ChoosingDecoder : IAudioDecoder
    {
        private readonly FakeDecoder _inner = new();
        public ConcurrentQueue<DecoderKind?> Asked { get; } = new();

        public AudioBuffer Decode(string path, CancellationToken ct = default) => _inner.Decode(path, ct);

        public DecodeResult DecodeFor(string path, DecoderKind? require, CancellationToken ct = default)
        {
            Asked.Enqueue(require);
            return new DecodeResult(_inner.Decode(path, ct), require ?? DecoderKind.BuiltIn);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_unknown_decoder_stops_a_split_that_has_begun_and_is_corrected_on_one_that_has_not(bool begun)
    {
        string source = _rig.Source(1, 3000), id = _rig.IdOf(source);
        var created = _rig.Library.CreateTrack(new NewTrack(id, "T", "htdemucs", LibraryKit.Sources, 3000, source, 1000));
        if (begun) _rig.Library.WriteChunk(id, 0, LibraryKit.Stems(2, 0, 1000, 1));
        _rig.Library.ReleaseWriter(id);
        string word = Path.Combine(_rig.Library.SongFolder(id), "decoder");
        File.WriteAllText(word, "quantum");
        using var manager = new JobManager(_rig.Library, _rig.Separator, new ChoosingDecoder(), new JobManagerOptions { ChunkSamples = 1000 });
        manager.Start();
        manager.RequestSplit(id, "a");
        Assert.True(manager.WaitIdle(TimeSpan.FromSeconds(20)));
        Assert.Equal(begun ? SplitState.Failed : SplitState.Done, manager.StatusOf(id)!.State);
        Assert.Equal(begun ? "quantum" : "builtin\n", File.ReadAllText(word));
        if (begun) Assert.Throws<SongLibraryException>(() => manager.Resume(id));
        Assert.NotNull(created);
    }

    [Fact]
    public void Taking_over_from_a_program_with_another_decoder_decodes_again_with_that_one()
    {
        string source = _rig.Source(1, 3000), id = _rig.IdOf(source);
        using var elsewhere = new StemLibrary(_rig.Root, Shared);
        elsewhere.CreateTrack(new NewTrack(id, "T", "htdemucs", LibraryKit.Sources, 3000, source, 1000));
        var decoder = new ChoosingDecoder();
        using var manager = new JobManager(_rig.Library, _rig.Separator, decoder, new JobManagerOptions { ChunkSamples = 1000, FollowPoll = TimeSpan.FromMilliseconds(20) });
        manager.Submit(source); // no chunk yet: decoded with the built-in one
        manager.Start();
        Wait(() => manager.IsFollowing(id), "following");
        elsewhere.WriteChunk(id, 0, LibraryKit.Stems(2, 0, 1000, 1)); // made with ffmpeg
        elsewhere.ReleaseWriter(id);
        Wait(() => _rig.Library.Info(id).Complete, "the rest");
        Assert.Equal(new DecoderKind?[] { null, DecoderKind.Ffmpeg }, decoder.Asked);
        Assert.False(File.Exists(Path.Combine(_rig.Library.SongFolder(id), "decoder")));
    }
}
