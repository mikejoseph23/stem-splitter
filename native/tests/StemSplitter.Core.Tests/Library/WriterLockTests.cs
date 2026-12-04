using System.Text.Json;
using StemSplitter.Core.Library;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Tests;

/// <summary>The writer lock protocol of <c>docs/library-format.md</c>, with two library instances standing in for two processes.</summary>
public class WriterLockTests : IDisposable
{
    private const string Id = "t-1";
    private readonly TempDir _temp = new();
    private readonly ManualClock _clock = new();
    private readonly List<StemLibrary> _open = new();

    public void Dispose()
    {
        foreach (var library in _open) library.Dispose();
        _temp.Dispose();
    }

    private string Root => _temp.Combine("lib");

    private StemLibrary Open(StemLibraryOptions? options = null)
    {
        var library = new StemLibrary(Root, options, _clock);
        _open.Add(library);
        return library;
    }

    private StemLibrary OpenWithTrack(out StemLibrary other)
    {
        var a = Open();
        a.CreateTrack(LibraryKit.Track(Id, LibraryKit.WriteSource(_temp.Path, "a.bin", "a")));
        other = Open();
        return a;
    }

    private string LockFile => Path.Combine(Root, Id, "writer.lock");

    [Fact]
    public void The_creator_holds_the_lock_and_the_file_carries_pid_app_and_unix_start_time()
    {
        var a = OpenWithTrack(out var b);
        Assert.Equal(LockState.Mine, a.GetLockState(Id));
        Assert.Equal(LockState.Other, b.GetLockState(Id));
        Assert.False(b.AcquireWriter(Id));
        Assert.True(a.HoldsWriter(Id));
        Assert.False(b.HoldsWriter(Id));

        using var body = JsonDocument.Parse(File.ReadAllBytes(LockFile));
        Assert.Equal(Environment.ProcessId, body.RootElement.GetProperty("pid").GetInt32());
        Assert.Equal("stem-splitter", body.RootElement.GetProperty("app").GetString());
        Assert.Equal((_clock.UtcNow - DateTimeOffset.UnixEpoch).TotalSeconds, body.RootElement.GetProperty("started").GetDouble(), 1.0);
    }

    [Fact]
    public void A_live_lock_is_never_taken_over_a_stale_one_is()
    {
        var a = OpenWithTrack(out var b);
        _clock.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(LockState.Other, b.GetLockState(Id)); // exactly 60 s is still live
        Assert.False(b.AcquireWriter(Id));

        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(LockState.Stale, b.GetLockState(Id));
        Assert.True(b.AcquireWriter(Id));
        Assert.Equal(LockState.Mine, b.GetLockState(Id));
        Assert.Equal(LockState.Other, a.GetLockState(Id));
        Assert.False(File.Exists(LockFile + ".stale"));
        Assert.Empty(Directory.GetFiles(Path.Combine(Root, Id), "writer.lock.stale.*"));
    }

    [Fact]
    public void Refreshing_the_lock_keeps_it_live()
    {
        var a = OpenWithTrack(out var b);
        _clock.Advance(TimeSpan.FromSeconds(50));
        Assert.True(a.RefreshWriter(Id));
        _clock.Advance(TimeSpan.FromSeconds(50));
        Assert.Equal(LockState.Other, b.GetLockState(Id));
    }

    [Fact]
    public void A_taken_over_writer_commits_nothing_and_becomes_a_follower()
    {
        var a = OpenWithTrack(out var b);
        _clock.Advance(TimeSpan.FromSeconds(61));
        Assert.True(b.AcquireWriter(Id));

        var stemsBefore = File.ReadAllBytes(Path.Combine(Root, Id, "stems.i16"));
        var metaBefore = File.ReadAllBytes(Path.Combine(Root, Id, "meta.json"));
        Assert.Throws<WriterLockHeldException>(() => a.WriteChunk(Id, 0, LibraryKit.Stems(2, 0, 1000, 1)));
        // a lost lock means no samples and no flag: the new holder's files are untouched
        Assert.Equal(stemsBefore, File.ReadAllBytes(Path.Combine(Root, Id, "stems.i16")));
        Assert.Equal(metaBefore, File.ReadAllBytes(Path.Combine(Root, Id, "meta.json")));
        Assert.False(a.HoldsWriter(Id));
        Assert.True(b.HoldsWriter(Id)); // and the loser did not remove the new holder's file
    }

    [Fact]
    public void Releasing_removes_only_our_own_lock()
    {
        var a = OpenWithTrack(out var b);
        _clock.Advance(TimeSpan.FromSeconds(61));
        Assert.True(b.AcquireWriter(Id));

        a.ReleaseWriter(Id); // a no longer owns the file on disk
        Assert.True(File.Exists(LockFile));
        Assert.True(b.HoldsWriter(Id));

        b.ReleaseWriter(Id);
        Assert.False(File.Exists(LockFile));
        Assert.Equal(LockState.None, a.GetLockState(Id));
    }

    [Fact]
    public void Taking_the_lock_re_reads_meta_json_so_flags_the_old_holder_committed_are_seen()
    {
        var a = OpenWithTrack(out var b);
        Assert.False(b.Info(Id).ChunksReady[0]); // b looks first
        a.WriteChunk(Id, 0, LibraryKit.Stems(2, 0, 1000, 1));
        a.ReleaseWriter(Id);

        Assert.True(b.AcquireWriter(Id));
        Assert.True(b.Info(Id).ChunksReady[0]);
        Assert.Equal(new[] { 1, 2, 3, 4 }, b.MissingChunks(Id));
    }

    [Fact]
    public void Acquiring_is_re_entrant()
    {
        var a = OpenWithTrack(out _);
        Assert.True(a.AcquireWriter(Id));
        Assert.True(a.AcquireWriter(Id));
    }

    [Fact]
    public void Writing_a_chunk_takes_a_free_lock_and_the_last_chunk_gives_it_up()
    {
        var a = OpenWithTrack(out var b);
        a.ReleaseWriter(Id);
        Assert.Equal(LockState.None, b.GetLockState(Id));

        b.WriteChunk(Id, 0, LibraryKit.Stems(2, 0, 1000, 1));
        Assert.Equal(LockState.Mine, b.GetLockState(Id));
        Assert.Throws<WriterLockHeldException>(() => a.WriteChunk(Id, 1, LibraryKit.Stems(2, 1000, 1000, 1)));

        LibraryKit.Complete(b, Id);
        Assert.Equal(LockState.None, b.GetLockState(Id));
        Assert.True(a.Info(Id).Complete);
    }

    [Fact]
    public void Disposing_releases_the_locks()
    {
        var a = OpenWithTrack(out _);
        Assert.True(File.Exists(LockFile));
        a.Dispose();
        Assert.False(File.Exists(LockFile));
    }

    [Fact]
    public void The_heartbeat_refreshes_the_lock_without_any_chunk_progress()
    {
        // A real clock and a short beat: a chunk can take longer than the staleness limit, so the beat must be on its own timer.
        var clock = new SystemClock();
        using var library = new StemLibrary(_temp.Combine("beat"), new StemLibraryOptions { LockHeartbeat = TimeSpan.FromMilliseconds(40) }, clock);
        library.CreateTrack(LibraryKit.Track(Id, LibraryKit.WriteSource(_temp.Path, "b.bin", "b")));
        var lockFile = Path.Combine(_temp.Combine("beat"), Id, "writer.lock");

        File.SetLastWriteTimeUtc(lockFile, DateTime.UtcNow.AddSeconds(-30));
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline && File.GetLastWriteTimeUtc(lockFile) < DateTime.UtcNow.AddSeconds(-5)) Thread.Sleep(20);

        Assert.True(File.GetLastWriteTimeUtc(lockFile) >= DateTime.UtcNow.AddSeconds(-5), "the heartbeat did not refresh the lock");
    }

    [Fact]
    public void A_lock_that_went_missing_is_noticed_by_the_next_write()
    {
        var a = OpenWithTrack(out _);
        File.Delete(LockFile);
        Assert.False(a.RefreshWriter(Id));
        // the library notices on its own, and a write takes the (free) lock again instead of failing
        a.WriteChunk(Id, 0, LibraryKit.Stems(2, 0, 1000, 1));
        Assert.True(a.HoldsWriter(Id));
    }

    [Fact]
    public void A_track_in_a_newer_format_can_be_read_but_not_changed()
    {
        var a = OpenWithTrack(out _);
        LibraryKit.Complete(a, Id);
        a.Dispose();
        var metaPath = Path.Combine(Root, Id, "meta.json");
        File.WriteAllText(metaPath, File.ReadAllText(metaPath).Replace("\"format\":2", "\"format\":3"));

        var reader = Open();
        Assert.Equal(3, reader.Info(Id).Format);
        Assert.NotEmpty(reader.ReadChunk(Id, 0));
        Assert.Throws<InvalidOperationException>(() => reader.AcquireWriter(Id));
    }
}
