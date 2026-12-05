using StemSplitter.Core.Library;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Tests.Live;

public class DemoSongTests : IDisposable
{
    private readonly TempDir _temp = new("ssdemo");

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void A_configured_file_wins_over_the_library()
    {
        using var library = LibraryKit.Open(_temp.Combine("lib"));
        Assert.Equal(new DemoSongRef("/songs/a.m4a", null), new DemoSong("/songs/a.m4a", library).Find());
    }

    [Fact]
    public void Without_one_it_is_the_most_recently_used_library_song_that_still_has_its_original()
    {
        var clock = new ManualClock();
        using var library = LibraryKit.Open(_temp.Combine("lib"), clock);
        library.CreateTrack(LibraryKit.Track("old", LibraryKit.WriteSource(_temp.Path, "old.bin", "old")));
        clock.Advance(TimeSpan.FromMinutes(1));
        library.CreateTrack(LibraryKit.Track("new", LibraryKit.WriteSource(_temp.Path, "new.bin", "new")));
        clock.Advance(TimeSpan.FromMinutes(1));
        library.CreateTrack(LibraryKit.Track("live", LibraryKit.WriteSource(_temp.Path, "live.bin", "live"), kind: TrackKind.Capture));

        var song = new DemoSong(null, library);
        Assert.Equal(new DemoSongRef(library.SourcePath("new"), "new"), song.Find());

        File.Delete(library.SourcePath("new"));
        Assert.Equal("old", song.Find()!.TrackId);
    }

    [Fact]
    public void With_nothing_to_play_it_says_so()
    {
        using var library = LibraryKit.Open(_temp.Combine("lib"));
        var song = new DemoSong("", library);
        Assert.Null(song.Find());
        Assert.Throws<InvalidOperationException>(() => song.Require());
    }
}
