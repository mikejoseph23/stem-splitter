using StemSplitter.Core.Library;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Tests;

/// <summary>Eviction: oldest first, down to the cap, sparing pinned, locked, recently used and caller-protected tracks.</summary>
public class EvictionTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly ManualClock _clock = new();

    public void Dispose() => _temp.Dispose();

    // One track is 2 stems x 2 channels x 5000 samples x 2 bytes = 40000 bytes of stems, plus a few small files.
    private StemLibrary Open(long maxBytes) =>
        new(_temp.Combine("lib"), new StemLibraryOptions { MaxBytes = maxBytes }, _clock);

    /// <summary>Makes tracks one per ten minutes, so "a" is the oldest and the others are all past the five-minute window.</summary>
    private void MakeTracks(StemLibrary library, params string[] ids)
    {
        foreach (var id in ids)
        {
            LibraryKit.MakeComplete(library, _temp.Path, id);
            _clock.Advance(TimeSpan.FromMinutes(10));
        }
    }

    [Fact]
    public void Evicts_the_oldest_first_and_stops_as_soon_as_the_library_fits()
    {
        using var library = Open(maxBytes: 90_000); // room for two tracks, not three
        MakeTracks(library, "a", "b", "c");
        Assert.Equal(new[] { "a" }, library.Evict());
        Assert.Equal(new[] { "c", "b" }, library.List().Select(t => t.Id));
    }

    [Fact]
    public void Using_a_track_makes_it_young_again()
    {
        using var library = Open(maxBytes: 90_000);
        MakeTracks(library, "a", "b", "c");
        library.ReadChunk("a", 0); // touches used at the current time...
        _clock.Advance(TimeSpan.FromMinutes(6)); // ...and then more than five minutes pass
        Assert.Equal(new[] { "b" }, library.Evict());
    }

    [Fact]
    public void Never_a_track_used_in_the_last_five_minutes_even_when_over_the_cap()
    {
        using var library = Open(maxBytes: 1);
        LibraryKit.MakeComplete(library, _temp.Path, "a");
        _clock.Advance(TimeSpan.FromMinutes(4));
        Assert.Empty(library.Evict());
        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(new[] { "a" }, library.Evict());
    }

    [Fact]
    public void Never_a_pinned_track()
    {
        using var library = Open(maxBytes: 1);
        MakeTracks(library, "a");
        LibraryKit.MakeComplete(library, _temp.Path, "p", pinned: true);
        _clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(new[] { "a" }, library.Evict());
        Assert.True(library.Has("p"));
    }

    [Fact]
    public void Never_a_track_with_a_live_writer_lock_including_our_own()
    {
        using var library = Open(maxBytes: 1);
        library.CreateTrack(LibraryKit.Track("mine", LibraryKit.WriteSource(_temp.Path, "m.bin", "m"))); // we hold its lock
        using var other = new StemLibrary(_temp.Combine("lib"), clock: _clock);
        MakeTracks(library, "done");
        other.CreateTrack(LibraryKit.Track("theirs", LibraryKit.WriteSource(_temp.Path, "t.bin", "t"))); // the other holds this one
        _clock.Advance(TimeSpan.FromMinutes(30));
        library.RefreshWriter("mine");
        other.RefreshWriter("theirs");

        Assert.Equal(new[] { "done" }, library.Evict());
        Assert.True(library.Has("mine"));
        Assert.True(library.Has("theirs"));
    }

    [Fact]
    public void A_stale_lock_no_longer_protects()
    {
        using var library = Open(maxBytes: 1);
        using var other = new StemLibrary(_temp.Combine("lib"), clock: _clock);
        other.CreateTrack(LibraryKit.Track("crashed", LibraryKit.WriteSource(_temp.Path, "c.bin", "c")));
        _clock.Advance(TimeSpan.FromMinutes(30)); // nobody refreshed it
        Assert.Equal(new[] { "crashed" }, library.Evict());
    }

    [Fact]
    public void Never_a_track_the_caller_protects()
    {
        using var library = Open(maxBytes: 1);
        MakeTracks(library, "a", "b");
        Assert.Equal(new[] { "b" }, library.Evict(new[] { "a" }));
        Assert.True(library.Has("a"));
    }

    [Fact]
    public void May_leave_the_library_over_the_cap_when_everything_is_protected()
    {
        using var library = Open(maxBytes: 1);
        MakeTracks(library, "a", "b");
        Assert.Empty(library.Evict(new[] { "a", "b" }));
        Assert.Equal(2, library.List().Count);
    }

    [Fact]
    public void Uses_last_used_from_meta_json_for_a_track_with_no_used_file()
    {
        using var library = Open(maxBytes: 1);
        MakeTracks(library, "a");
        File.Delete(Path.Combine(_temp.Combine("lib"), "a", "used")); // as a format 1 writer would leave it
        // meta.json's last_used is the time of the last chunk commit, ten minutes ago on the manual clock
        Assert.Equal(new[] { "a" }, library.Evict());
    }

    [Fact]
    public void Sizes_count_every_file_in_the_folder()
    {
        using var library = Open(maxBytes: long.MaxValue);
        MakeTracks(library, "a");
        var folder = Path.Combine(_temp.Combine("lib"), "a");
        long expected = new DirectoryInfo(folder).GetFiles().Sum(f => f.Length);
        Assert.Equal(expected, library.TrackBytes("a"));
        Assert.True(library.TrackBytes("a") > 40_000);
        Assert.Equal(expected, library.TotalBytes());
    }
}
