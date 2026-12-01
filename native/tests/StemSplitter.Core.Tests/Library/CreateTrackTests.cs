using StemSplitter.Core.Library;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Tests;

public class CreateTrackTests : IDisposable
{
    private const string Id = "t-1";
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Root => _temp.Combine("lib");

    [Fact]
    public void Creating_writes_every_file_of_the_format_and_meta_json_last()
    {
        using var library = LibraryKit.Open(Root);
        var source = LibraryKit.WriteSource(_temp.Path, "Song.MP3", "bytes");
        var info = library.CreateTrack(LibraryKit.Track(Id, source, samples: 2500, chunk: 1000, title: "Song"));

        var folder = Path.Combine(Root, Id);
        Assert.Equal("bytes", File.ReadAllText(Path.Combine(folder, "source.mp3"))); // extension lower-cased
        Assert.Equal(2 * 2 * 2500 * 2, new FileInfo(Path.Combine(folder, "stems.i16")).Length);
        Assert.True(File.Exists(Path.Combine(folder, "used")));
        Assert.True(File.Exists(Path.Combine(folder, "writer.lock")));
        Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
        Assert.Equal(new[] { false, false, false }, info.ChunksReady);
        Assert.Equal(2, info.Format);
        Assert.Equal(TrackKind.File, info.Kind);
        Assert.False(info.Pinned);
        Assert.Equal(".mp3", System.Text.Json.JsonDocument.Parse(library.RawMeta(Id)).RootElement.GetProperty("source_ext").GetString());
    }

    [Fact]
    public void A_file_without_an_extension_is_kept_as_bin()
    {
        using var library = LibraryKit.Open(Root);
        var source = LibraryKit.WriteSource(_temp.Path, "noext", "x");
        library.CreateTrack(LibraryKit.Track(Id, source));
        Assert.EndsWith("source.bin", library.SourcePath(Id));
    }

    [Fact]
    public void Creating_an_existing_track_returns_it_without_changing_anything()
    {
        using var library = LibraryKit.Open(Root);
        var source = LibraryKit.WriteSource(_temp.Path, "a.bin", "a");
        library.CreateTrack(LibraryKit.Track(Id, source, title: "First"));
        var again = library.CreateTrack(LibraryKit.Track(Id, source, title: "Second", samples: 99999));
        Assert.Equal("First", again.Title);
        Assert.Equal(5000, again.NumSamples);
    }

    [Fact]
    public void A_failed_create_leaves_no_folder_behind()
    {
        using var library = LibraryKit.Open(Root);
        Assert.Throws<FileNotFoundException>(() => library.CreateTrack(LibraryKit.Track(Id, _temp.Combine("missing.wav"))));
        Assert.False(Directory.Exists(Path.Combine(Root, Id)));
        Assert.False(library.Has(Id));
        Assert.Empty(library.List());
    }

    [Theory]
    [InlineData("../evil")]
    [InlineData("a/b")]
    [InlineData(".hidden")]
    [InlineData("")]
    [InlineData("has space")]
    public void Ids_cannot_escape_the_library_root(string id)
    {
        using var library = LibraryKit.Open(Root);
        var source = LibraryKit.WriteSource(_temp.Path, "a.bin", "a");
        Assert.Throws<ArgumentException>(() => library.CreateTrack(LibraryKit.Track(id, source)));
        Assert.False(library.Has(id));
        Assert.Throws<TrackNotFoundException>(() => library.Info(id));
    }

    [Fact]
    public void Empty_tracks_and_bad_chunk_sizes_are_rejected()
    {
        using var library = LibraryKit.Open(Root);
        var source = LibraryKit.WriteSource(_temp.Path, "a.bin", "a");
        Assert.Throws<ArgumentException>(() => library.CreateTrack(LibraryKit.Track(Id, source, samples: 0)));
        Assert.Throws<ArgumentException>(() => library.CreateTrack(LibraryKit.Track(Id, source, chunk: 0)));
    }

    [Fact]
    public void Capture_ids_and_kinds()
    {
        var id = StemLibrary.NewCaptureTrackId("htdemucs");
        Assert.Matches("^live[0-9a-f]{12}-htdemucs$", id);
        Assert.NotEqual(id, StemLibrary.NewCaptureTrackId("htdemucs"));

        using var library = LibraryKit.Open(Root);
        var source = LibraryKit.WriteSource(_temp.Path, "mix.wav", "x");
        var info = library.CreateTrack(LibraryKit.Track(id, source, kind: TrackKind.Capture, pinned: true));
        Assert.Equal(TrackKind.Capture, info.Kind);
        Assert.True(info.Pinned);
    }

    [Fact]
    public void The_id_of_a_file_is_the_first_16_hex_of_its_streamed_sha256_then_the_model()
    {
        var path = LibraryKit.WriteSource(_temp.Path, "hello.txt", "hello");
        // sha256("hello") = 2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824
        Assert.Equal("2cf24dba5fb0a30e-htdemucs", StemLibrary.TrackIdForFile(path, "htdemucs"));
        Assert.Equal("2cf24dba5fb0a30e-m", StemLibrary.MakeTrackId("2CF24DBA5FB0A30E26E83B2AC5B9E29E1B161E5C1FA7425E73043362938B9824", "m"));
    }

    [Fact]
    public void A_creator_waits_for_a_creator_still_at_it_and_then_uses_its_track()
    {
        // Another process made the folder and holds a fresh lock, but meta.json is not there yet.
        var staging = _temp.Combine("staging");
        using (var other = LibraryKit.Open(staging))
        {
            other.CreateTrack(LibraryKit.Track(Id, LibraryKit.WriteSource(_temp.Path, "a.bin", "a"), title: "Theirs"));
        }
        var folder = Path.Combine(Root, Id);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "writer.lock"), "{}");

        using var library = new StemLibrary(Root);
        var finisher = new Thread(() =>
        {
            Thread.Sleep(300);
            foreach (var name in new[] { "stems.i16", "meta.json" }) // meta.json last, as the format says
                File.Copy(Path.Combine(staging, Id, name), Path.Combine(folder, name));
        });
        finisher.Start();

        var info = library.CreateTrack(LibraryKit.Track(Id, LibraryKit.WriteSource(_temp.Path, "b.bin", "b"), title: "Ours"));
        finisher.Join();
        Assert.Equal("Theirs", info.Title);
        Assert.False(library.HoldsWriter(Id));
    }

    [Fact]
    public void A_folder_with_no_lock_that_is_not_new_is_debris_and_is_replaced()
    {
        var folder = Path.Combine(Root, Id);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "stems.i16"), "leftover");
        Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow.AddMinutes(-5));

        using var library = new StemLibrary(Root);
        var info = library.CreateTrack(LibraryKit.Track(Id, LibraryKit.WriteSource(_temp.Path, "a.bin", "a")));
        Assert.Equal(5000, info.NumSamples);
        Assert.Equal(2 * 2 * 5000 * 2, new FileInfo(Path.Combine(folder, "stems.i16")).Length);
    }

    [Fact]
    public void A_folder_with_a_stale_lock_is_debris_too()
    {
        var folder = Path.Combine(Root, Id);
        Directory.CreateDirectory(folder);
        var stale = Path.Combine(folder, "writer.lock");
        File.WriteAllText(stale, "{}");
        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddMinutes(-5));

        using var library = new StemLibrary(Root);
        Assert.Equal(Id, library.CreateTrack(LibraryKit.Track(Id, LibraryKit.WriteSource(_temp.Path, "a.bin", "a"))).Id);
    }

    [Fact]
    public void Two_creators_of_the_same_track_end_up_with_one_valid_track_and_one_lock_holder()
    {
        for (int round = 0; round < 8; round++)
        {
            var root = _temp.Combine("race", round.ToString());
            var source = LibraryKit.WriteSource(_temp.Path, $"r{round}.bin", "r");
            using var a = new StemLibrary(root);
            using var b = new StemLibrary(root);
            using var gate = new Barrier(2);
            TrackInfo? infoA = null, infoB = null;
            Exception? failure = null;
            void Create(StemLibrary library, Action<TrackInfo> store)
            {
                try { gate.SignalAndWait(); store(library.CreateTrack(LibraryKit.Track(Id, source))); }
                catch (Exception e) { failure = e; }
            }
            var ta = new Thread(() => Create(a, i => infoA = i));
            var tb = new Thread(() => Create(b, i => infoB = i));
            ta.Start();
            tb.Start();
            ta.Join();
            tb.Join();
            Assert.Null(failure);

            Assert.Equal(Id, infoA!.Id);
            Assert.Equal(Id, infoB!.Id);
            Assert.Equal(1, new[] { a.HoldsWriter(Id), b.HoldsWriter(Id) }.Count(h => h));
            Assert.Equal(5000, new StemLibrary(root).Info(Id).NumSamples);
        }
    }
}
