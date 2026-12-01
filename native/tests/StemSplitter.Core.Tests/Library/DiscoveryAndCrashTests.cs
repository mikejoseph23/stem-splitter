using StemSplitter.Core.Library;

namespace StemSplitter.Core.Tests;

/// <summary>Rescanning other processes' changes, and what a crash can and cannot leave behind.</summary>
public class DiscoveryAndCrashTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Root => _temp.Combine("lib");

    [Fact]
    public void Listing_rescans_so_tracks_other_processes_made_or_deleted_appear_and_vanish()
    {
        using var mine = LibraryKit.Open(Root);
        using var theirs = LibraryKit.Open(Root);
        Assert.Empty(mine.List());

        LibraryKit.MakeComplete(theirs, _temp.Path, "x-1");
        Assert.Equal(new[] { "x-1" }, mine.List().Select(t => t.Id));
        Assert.True(mine.Has("x-1")); // and by id, without a listing

        theirs.Delete("x-1");
        Assert.Empty(mine.List());
        Assert.False(mine.Has("x-1"));
        Assert.Throws<TrackNotFoundException>(() => mine.Info("x-1"));
    }

    [Fact]
    public void A_track_made_after_opening_is_found_by_id_without_a_listing()
    {
        using var mine = LibraryKit.Open(Root);
        using var theirs = LibraryKit.Open(Root);
        LibraryKit.MakeComplete(theirs, _temp.Path, "x-1");
        Assert.True(mine.Info("x-1").Complete);
    }

    [Fact]
    public void Dot_folders_and_debris_are_not_tracks()
    {
        Directory.CreateDirectory(Path.Combine(Root, ".uploads"));
        File.WriteAllText(Path.Combine(Root, ".uploads", "meta.json"), "{}");
        Directory.CreateDirectory(Path.Combine(Root, "no-meta"));
        Directory.CreateDirectory(Path.Combine(Root, "bad-meta"));
        File.WriteAllText(Path.Combine(Root, "bad-meta", "meta.json"), "{not json");
        File.WriteAllText(Path.Combine(Root, "bad-meta", "stems.i16"), "");
        File.WriteAllText(Path.Combine(Root, "loose-file.txt"), "x");

        using var library = LibraryKit.Open(Root);
        Assert.Empty(library.List());
    }

    [Fact]
    public void A_meta_whose_id_is_not_its_folder_name_is_not_a_track()
    {
        using var theirs = LibraryKit.Open(Root);
        LibraryKit.MakeComplete(theirs, _temp.Path, "x-1");
        Directory.Move(Path.Combine(Root, "x-1"), Path.Combine(Root, "renamed"));
        using var mine = LibraryKit.Open(Root);
        Assert.Empty(mine.List());
    }

    [Fact]
    public void A_track_without_stems_is_not_a_track()
    {
        using var theirs = LibraryKit.Open(Root);
        LibraryKit.MakeComplete(theirs, _temp.Path, "x-1");
        File.Delete(Path.Combine(Root, "x-1", "stems.i16"));
        using var mine = LibraryKit.Open(Root);
        Assert.Empty(mine.List());
    }

    [Fact]
    public void Most_recently_used_comes_first()
    {
        var clock = new StemSplitter.Core.Platform.ManualClock();
        using var library = LibraryKit.Open(Root, clock);
        foreach (var id in new[] { "a", "b", "c" })
        {
            LibraryKit.MakeComplete(library, _temp.Path, id);
            clock.Advance(TimeSpan.FromMinutes(1));
        }
        library.ReadChunk("a", 0); // a is now the freshest
        Assert.Equal(new[] { "a", "c", "b" }, library.List().Select(t => t.Id));
    }

    [Fact]
    public void Samples_without_a_flag_are_not_readable_and_are_still_missing()
    {
        // A crash after the samples reached the disk but before meta.json was replaced.
        using (var library = LibraryKit.Open(Root))
        {
            library.CreateTrack(LibraryKit.Track("t-1", LibraryKit.WriteSource(_temp.Path, "a.bin", "a")));
            library.WriteChunk("t-1", 0, LibraryKit.Stems(2, 0, 1000, 1));
        }
        using (var stems = new FileStream(Path.Combine(Root, "t-1", "stems.i16"), FileMode.Open, FileAccess.Write))
        {
            stems.Position = 1000 * 2; // chunk 1's first run, never flagged
            stems.Write(new byte[] { 1, 2, 3, 4, 5, 6 });
        }

        using var reopened = LibraryKit.Open(Root);
        Assert.Equal(new[] { 1, 2, 3, 4 }, reopened.MissingChunks("t-1"));
        Assert.Throws<ChunkNotReadyException>(() => reopened.ReadChunk("t-1", 1));
        // the next writer simply rewrites it
        reopened.WriteChunk("t-1", 1, LibraryKit.Stems(2, 1000, 1000, 1));
        Assert.Equal(Int16Pcm.ToFloat(Int16Pcm.ToInt16(LibraryKit.Value(1, 0, 0, 1000))), reopened.ReadChunk("t-1", 1)[0]);
    }

    [Fact]
    public void A_flag_on_disk_always_has_its_samples_on_disk()
    {
        // Read meta.json and stems.i16 from a second library the moment each chunk is flagged: whatever the flag says is ready, reads back exactly.
        using var writer = LibraryKit.Open(Root);
        using var reader = LibraryKit.Open(Root);
        writer.CreateTrack(LibraryKit.Track("t-1", LibraryKit.WriteSource(_temp.Path, "a.bin", "a")));
        for (int i = 0; i < 5; i++)
        {
            writer.WriteChunk("t-1", i, LibraryKit.Stems(2, i * 1000L, 1000, 2));
            var seen = reader.Info("t-1");
            for (int j = 0; j <= i; j++)
            {
                Assert.True(seen.ChunksReady[j]);
                var floats = reader.ReadChunk("t-1", j);
                Assert.Equal(Int16Pcm.ToFloat(Int16Pcm.ToInt16(LibraryKit.Value(2, 1, 1, j * 1000L + 7))), floats[(1 * 2 + 1) * 1000 + 7]);
            }
        }
    }

    [Fact]
    public void Pinning_needs_the_lock_and_survives_a_reopen()
    {
        using var a = LibraryKit.Open(Root);
        using var b = LibraryKit.Open(Root);
        a.CreateTrack(LibraryKit.Track("t-1", LibraryKit.WriteSource(_temp.Path, "a.bin", "a")));
        Assert.Throws<WriterLockHeldException>(() => b.SetPinned("t-1", true)); // a is separating it
        LibraryKit.Complete(a, "t-1");
        b.SetPinned("t-1", true);
        Assert.True(a.Info("t-1").Pinned);
        Assert.Equal(StemSplitter.Core.Library.LockState.None, a.GetLockState("t-1")); // b gave the lock back
        b.SetPinned("t-1", false);
        Assert.False(new StemLibrary(Root).Info("t-1").Pinned);
    }

    [Fact]
    public void Deleting_a_track_removes_its_folder_and_drops_our_lock_record()
    {
        using var library = LibraryKit.Open(Root);
        library.CreateTrack(LibraryKit.Track("t-1", LibraryKit.WriteSource(_temp.Path, "a.bin", "a")));
        library.Delete("t-1");
        Assert.False(Directory.Exists(Path.Combine(Root, "t-1")));
        Assert.False(library.HoldsWriter("t-1"));
        Assert.Throws<TrackNotFoundException>(() => library.Delete("t-1"));
    }
}
