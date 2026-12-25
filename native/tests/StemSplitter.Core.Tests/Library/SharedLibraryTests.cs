using System.Security.Cryptography;
using System.Text.Json.Nodes;
using StemSplitter.Conformance;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Library;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Tests;

/// <summary>
/// A format 3 library: adding, keeping, deleting, cleaning up, and libraries this version may not write. Two
/// <see cref="StemLibrary"/> objects on one folder stand for two programs.
/// </summary>
public class SharedLibraryTests : IDisposable
{
    private const string Id = "0123456789abcdef-htdemucs";
    private const string Other = "fedcba9876543210-htdemucs";
    private readonly TempDir _temp = new("stem-shared");
    private readonly ManualClock _clock = new(DateTimeOffset.UtcNow);

    public void Dispose() => _temp.Dispose();

    private string Root => _temp.Combine("lib");
    private string Folder(string id = Id) => Path.Combine(Root, "songs", id);
    private string Source(string content = "a") => LibraryKit.WriteSource(_temp.Path, "My Song.MP3", content);

    private StemLibrary Open(long maxBytes = StemLibraryOptions.DefaultMaxBytes, TimeSpan? grace = null, TimeSpan? addWait = null, ILibraryFiles? files = null) =>
        new(Root, new StemLibraryOptions
        {
            Layout = LibraryLayout.Shared, MaxBytes = maxBytes, DeleteGrace = grace, AddWait = addWait ?? TimeSpan.FromSeconds(10),
            RecentUse = TimeSpan.Zero, DeleteRetry = TimeSpan.FromMilliseconds(50),
        }, _clock, files: files);

    private static void WaitUntil(Func<bool> done, string what)
    {
        for (var end = DateTime.UtcNow.AddSeconds(20); !done(); Thread.Sleep(5))
            if (DateTime.UtcNow > end) throw new TimeoutException(what);
    }

    private static Dictionary<string, string> Everything(string root) =>
        Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).ToDictionary(
            p => Path.GetRelativePath(root, p),
            p => File.Exists(p) ? $"{File.GetLastWriteTimeUtc(p).Ticks} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)))}" : "folder");

    // ------------------------------------------------------------------------------------ library.json

    [Fact]
    public void A_new_library_gets_its_numbers_and_a_note_for_people_and_existing_files_stay()
    {
        using (Open()) { }
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"library_format": 3, "min_reader": 3, "min_writer": 3}"""), JsonNode.Parse(File.ReadAllText(Path.Combine(Root, "library.json")))));
        File.WriteAllText(Path.Combine(Root, "Read me.txt"), "mine");
        File.WriteAllText(Path.Combine(Root, "library.json"), """{"library_format": 3.0, "min_reader": 3, "min_writer": 3, "x_new": 1}""");
        using var again = Open();
        Assert.Equal(LibraryAccess.ReadWrite, again.Access);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(Root, "Read me.txt")));
        Assert.Contains("x_new", File.ReadAllText(Path.Combine(Root, "library.json")));
    }

    [Theory]
    [InlineData("newer-writer")]
    [InlineData("newer-reader")]
    [InlineData("damaged")]
    public void A_library_this_version_may_not_write_stays_as_it_is_byte_for_byte(string name)
    {
        LibraryKit.CopyDirectory(Path.Combine(GoldenFiles.Dir("library-v3"), name), Root);
        string songs = Path.Combine(Root, "songs");
        string? id = Directory.Exists(songs) ? Directory.GetDirectories(songs).Select(p => Path.GetFileName(p)).FirstOrDefault(p => SongIds.IsSong(p)) : null;
        Directory.CreateDirectory(Path.Combine(songs, ".trash-" + Id + "-00000000"));
        var before = Everything(Root);
        using (var library = Open(maxBytes: 0))
        {
            Assert.NotNull(library.AccessProblem);
            library.List();
            library.Songs();
            Assert.Empty(library.Evict());
            Assert.Throws<SongLibraryException>(() => library.AddSong(new NewSong(Id, Source(), "T")));
            Assert.Throws<SongLibraryException>(() => library.CreateTrack(LibraryKit.Track(Id, Source())));
            if (id is not null)
            {
                Assert.Throws<SongLibraryException>(() => library.SetKeep(id, true));
                Assert.Throws<SongLibraryException>(() => library.Delete(id));
                Assert.Throws<SongLibraryException>(() => library.AcquireWriter(id));
                if (name == "newer-writer") library.Touch(id);
            }
        }
        Assert.Equal(before, Everything(Root));
    }

    [Fact]
    public void A_library_that_a_newer_app_upgrades_meanwhile_is_not_written_any_more()
    {
        using var library = Open();
        library.CreateTrack(LibraryKit.Track(Id, Source()));
        library.WriteChunk(Id, 1, LibraryKit.Stems(2, 1000, 1000, 1));
        File.WriteAllText(Path.Combine(Root, "library.json"), """{"library_format": 4, "min_reader": 3, "min_writer": 4}""");
        var before = Everything(Folder());
        Assert.Throws<SongLibraryException>(() => library.WriteChunk(Id, 0, LibraryKit.Stems(2, 0, 1000, 1)));
        Assert.Single(library.List());
        Assert.Equal(4000, library.ReadChunk(Id, 1).Length); // playing goes on
        library.EnsurePeaks(Id, new AudioBuffer(2, 100));
        library.Dispose();
        Assert.Equal(before, Everything(Folder()));
    }

    // ----------------------------------------------------------------------------------------- adding

    [Fact]
    public void An_added_song_has_its_file_and_names_and_nothing_else()
    {
        using var library = Open();
        Assert.True(library.AddSong(new NewSong(Id, Source(), "Titre é", "Band")));
        Assert.Equal(new[] { "song.json", "source.mp3", "used" }, Directory.GetFileSystemEntries(Folder()).Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal));
        var song = library.FindSong(Id)!;
        Assert.Equal((SongState.Added, "Titre é", "Band", "My Song.MP3", "stem-splitter", true, false), (song.State, song.Title, song.Artist, song.SourceName, song.AddedBy, song.CanSplit, song.Kept));
        Assert.Equal("Band - Titre é", song.Label);
        Assert.Empty(library.List()); // nothing to play yet
        Assert.False(library.AddSong(new NewSong(Id, Source(), "Another title", Keep: true)));
        Assert.Equal(("Titre é", true), (library.FindSong(Id)!.Title, library.FindSong(Id)!.Kept));
        Assert.Empty(Directory.GetDirectories(Path.Combine(Root, "songs"), ".new-*"));
        Assert.Throws<ArgumentException>(() => library.AddSong(new NewSong("../x", Source(), "T")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_added_song_survives_a_split_that_fails_before_meta_json(bool shared)
    {
        var options = new StemLibraryOptions { Layout = shared ? LibraryLayout.Shared : LibraryLayout.Plain };
        using var library = new StemLibrary(Root, options, _clock, files: new Refusing { Free = 100 });
        library.AddSong(new NewSong(Id, Source(), "Mine"));
        string folder = library.SongFolder(Id);
        Directory.CreateDirectory(Path.Combine(folder, "parts"));
        File.WriteAllText(Path.Combine(folder, "parts", "x_unknown"), "mine");
        var before = Everything(folder);

        var refused = Assert.Throws<SongLibraryException>(() => library.CreateTrack(LibraryKit.Track(Id, Source(), title: "Not mine") with { Decoder = DecoderKind.BuiltIn }));
        Assert.Equal(LibraryProblem.DiskFull, refused.Problem);
        Assert.Equal(before, Everything(folder));
        Assert.Equal(SongState.Added, library.FindSong(Id)!.State);

        using var roomy = new StemLibrary(Root, options, _clock);
        roomy.CreateTrack(LibraryKit.Track(Id, Source(), title: "Not mine"));
        Assert.Equal("Mine", roomy.Info(Id).Title);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(folder, "parts", "x_unknown")));
    }

    [Fact]
    public void A_damaged_song_is_repaired_by_adding_its_file_again()
    {
        using var library = Open();
        Directory.CreateDirectory(Folder());
        File.WriteAllText(Path.Combine(Folder(), "song.json"), "{ cut o");
        File.WriteAllText(Path.Combine(Folder(), "x_unknown"), "?");
        Assert.Equal(SongState.Damaged, library.FindSong(Id)!.State);
        Assert.False(library.AddSong(new NewSong(Id, Source(), "Again")));
        Assert.Equal((SongState.Added, "Again", "source.mp3"), (library.FindSong(Id)!.State, library.FindSong(Id)!.Title, library.FindSong(Id)!.SourceFile));
        Assert.True(File.Exists(Path.Combine(Folder(), "x_unknown")));
    }

    [Theory]
    [InlineData("song.json")]
    [InlineData("no source")]
    [InlineData("meta.json")]
    [InlineData("damaged")]
    public void Adding_the_file_again_puts_a_missing_original_back(string described)
    {
        using var library = Open();
        library.AddSong(new NewSong(Id, Source(), "First"));
        if (described is "meta.json" or "damaged") Split(library, Id);
        string json = Path.Combine(Folder(), "song.json");
        var song = JsonNode.Parse(File.ReadAllText(json))!.AsObject();
        song["title"] = "Mine";
        song["x_future"] = new JsonArray(1);
        if (described == "no source") song.Remove("source");
        File.WriteAllText(json, song.ToJsonString());
        if (described == "meta.json") File.Delete(json);
        else if (described == "damaged") File.WriteAllText(json, "{ cut o");
        Directory.CreateDirectory(Path.Combine(Folder(), "parts"));
        File.WriteAllText(Path.Combine(Folder(), "parts", "x"), "mine");
        Dictionary<string, string> Now() => Everything(Folder()).Where(f => !f.Key.StartsWith("source.", StringComparison.Ordinal) && !(described == "no source" && f.Key == "song.json"))
            .ToDictionary(f => f.Key, f => f.Value);
        var before = Now();
        File.Delete(Path.Combine(Folder(), "source.mp3"));
        string again = LibraryKit.WriteSource(_temp.Path, "Same bytes.WAV", "a"); // the name may be another one today

        if (described == "meta.json") library.CreateTrack(LibraryKit.Track(Id, again, title: "Not mine"));
        else Assert.False(library.AddSong(new NewSong(Id, again, "Not mine")));
        var found = library.FindSong(Id)!;
        Assert.Equal(described == "no source" ? "source.wav" : "source.mp3", found.SourceFile);
        Assert.Equal(File.ReadAllBytes(again), File.ReadAllBytes(Path.Combine(Folder(), found.SourceFile!)));
        Assert.Equal(before, Now());
        if (described != "no source") return;
        song["source"] = "source.wav";
        Assert.True(JsonNode.DeepEquals(song, JsonNode.Parse(File.ReadAllText(json))));
    }

    [Fact]
    public void A_persons_own_files_may_be_written_beside_a_newer_split()
    {
        using var library = Open();
        Split(library, Id);
        string meta = Path.Combine(Folder(), "meta.json"), json = Path.Combine(Folder(), "song.json");
        File.WriteAllText(meta, File.ReadAllText(meta).Replace("\"format\":2", "\"format\":3"));
        File.Delete(Path.Combine(Folder(), "source.mp3"));
        Dictionary<string, string> Fixed() => Everything(Folder()).Where(f => f.Key is not ("keep" or "song.json")).ToDictionary(f => f.Key, f => f.Value);
        var before = Fixed();
        library.SetKeep(Id, true);
        Assert.True(library.FindSong(Id)!.Kept);
        library.SetKeep(Id, false);
        Assert.False(library.AddSong(new NewSong(Id, Source(), "T", Keep: true)));
        Assert.True(library.FindSong(Id)!.Kept);
        Assert.Equal(before, Fixed());

        File.WriteAllText(meta, File.ReadAllText(meta).Replace("\"num_chunks\":", "\"x_chunks\":")); // damaged, and still a newer one
        File.Delete(json);
        before = Fixed();
        Assert.Equal(SongState.Damaged, library.FindSong(Id)!.State);
        Assert.False(library.AddSong(new NewSong(Id, Source(), "Repaired")));
        Assert.Equal(("Repaired", null), (library.FindSong(Id)!.Title, library.FindSong(Id)!.SourceFile));
        Assert.DoesNotContain("\"source\"", File.ReadAllText(json));
        Assert.Equal(before, Fixed());
    }

    /// <summary>Notes how old each temporary file looks just before it gets its name.</summary>
    private sealed class Watching : PortableLibraryFiles
    {
        public Dictionary<string, TimeSpan> Ages { get; } = new();

        public override void Replace(string temp, string target)
        {
            Ages[Path.GetFileName(target)] = DateTime.UtcNow - File.GetLastWriteTimeUtc(temp);
            base.Replace(temp, target);
        }
    }

    [Fact]
    public void A_copy_in_progress_looks_new_whatever_the_date_of_the_original()
    {
        var files = new Watching();
        string source = Source();
        File.SetLastWriteTimeUtc(source, DateTime.UtcNow.AddDays(-2));
        using var library = Open(files: files);
        library.AddSong(new NewSong(Id, source, "T"));
        Assert.InRange(files.Ages["source.mp3"], TimeSpan.FromMinutes(-1), TimeSpan.FromMinutes(5));
    }

    [Fact]
    public void A_song_with_stems_that_are_too_short_is_an_added_song_and_splits_again()
    {
        using var library = Open();
        library.CreateTrack(LibraryKit.Track(Id, Source()));
        library.ReleaseWriter(Id);
        using (var stems = new FileStream(Path.Combine(Folder(), "stems.i16"), FileMode.Open)) stems.SetLength(10);
        Assert.Equal(SongState.Added, library.FindSong(Id)!.State);
        library.CreateTrack(LibraryKit.Track(Id, Source()));
        LibraryKit.Complete(library, Id);
        Assert.Equal(SongState.Split, library.FindSong(Id)!.State);
    }

    [Fact]
    public async Task Programs_that_add_the_same_file_at_once_make_one_song()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "needs the probe program and Python, which the Windows lane does not have");
        string source = Source();
        var cs = Peer.CSharp(_temp.Combine("never"));
        var py = Peer.Python(_temp.Combine("never"));
        using (Open()) { }
        for (int round = 0; round < 3; round++)
        {
            string id = $"{round:x16}-htdemucs";
            var sessions = new[] { cs, cs, py }.Select(p => p.Start("add", "root", Root, "shared", true, "id", id, "source", source, "keep", p == py, "await-go", true)).ToList();
            foreach (var s in sessions) s.WaitFor("waiting");
            await Task.WhenAll(sessions.Select(s => Task.Run(() => s.Send(), TestContext.Current.CancellationToken)));
            var added = sessions.Select(s => s.WaitFor("added").GetProperty("new").GetBoolean()).ToList();
            foreach (var s in sessions) { s.Finish(); s.Dispose(); }
            Assert.Equal(1, added.Count(a => a));
            Assert.Equal(new[] { "keep", "song.json", "source.mp3", "used" }, Directory.GetFileSystemEntries(Folder(id)).Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal));
        }
        Assert.Empty(Directory.GetDirectories(Path.Combine(Root, "songs"), ".*"));
    }

    // ---------------------------------------------------------------------------------------- keeping

    [Fact]
    public void Another_program_can_keep_a_song_while_it_is_split()
    {
        using var splitting = Open();
        using var other = Open();
        splitting.CreateTrack(LibraryKit.Track(Id, Source()));
        splitting.WriteChunk(Id, 0, LibraryKit.Stems(2, 0, 1000, 1));
        Assert.Equal(SongState.Splitting, other.FindSong(Id)!.State);
        other.SetKeep(Id, true);
        LibraryKit.Complete(splitting, Id);
        Assert.Equal((SongState.Split, true), (other.FindSong(Id)!.State, other.FindSong(Id)!.Kept));
        other.SetKeep(Id, false);
        Assert.False(other.FindSong(Id)!.Kept);
        other.SetPinned(Id, true);
        other.SetKeep(Id, false); // clears the older mark too
        Assert.False(other.FindSong(Id)!.Kept);
    }

    // --------------------------------------------------------------------------------------- deleting

    [Fact]
    public void Deleting_during_a_split_stops_it_before_the_next_chunk_and_the_folder_follows()
    {
        using var splitting = Open();
        using var other = Open(grace: TimeSpan.FromMilliseconds(300));
        splitting.CreateTrack(LibraryKit.Track(Id, Source()));
        splitting.WriteChunk(Id, 0, LibraryKit.Stems(2, 0, 1000, 1));
        other.Delete(Id);
        Assert.True(Directory.Exists(Folder())); // everybody gets time to let go
        Assert.Throws<TrackNotFoundException>(() => splitting.WriteChunk(Id, 1, LibraryKit.Stems(2, 1000, 1000, 1)));
        Assert.False(File.Exists(Path.Combine(Folder(), "writer.lock")));
        Assert.False(splitting.Has(Id));
        Assert.Empty(splitting.Songs());
        Assert.Throws<TrackNotFoundException>(() => other.SetKeep(Id, true));
        WaitUntil(() => !Directory.Exists(Folder()), "the folder to go");
        WaitUntil(() => Directory.GetDirectories(Path.Combine(Root, "songs")).Length == 0, "the renamed folder to go");
    }

    [Fact]
    public void A_deletion_that_was_interrupted_is_finished_at_the_next_start()
    {
        using (var library = Open())
        {
            library.AddSong(new NewSong(Id, Source(), "Old"));
            library.AddSong(new NewSong(Other, Source(), "New"));
            library.Delete(Id);
            _clock.Advance(TimeSpan.FromSeconds(4));
            library.Delete(Other);
        }
        Assert.True(Directory.Exists(Folder()));
        Directory.CreateDirectory(Path.Combine(Root, "songs", ".trash-" + Id + "-12345678", "parts"));
        using var again = Open();
        Assert.False(Directory.Exists(Folder()));
        Assert.True(Directory.Exists(Folder(Other))); // not three seconds yet
        Assert.Empty(again.Songs());
        Assert.Empty(Directory.GetDirectories(Path.Combine(Root, "songs"), ".trash-*"));
    }

    [Fact]
    public void Adding_a_song_that_was_just_deleted_waits_for_the_old_folder_and_starts_afresh()
    {
        using var other = Open(grace: TimeSpan.FromMinutes(5));
        using var library = Open(addWait: TimeSpan.FromMilliseconds(100));
        library.AddSong(new NewSong(Id, Source(), "Old", Keep: true));
        other.Delete(Id);
        Assert.True(library.AddSong(new NewSong(Id, Source(), "New")));
        Assert.Equal(("New", false), (library.FindSong(Id)!.Title, library.FindSong(Id)!.Kept));
    }

    // ------------------------------------------------------------------------------------ cleaning up

    private void Split(StemLibrary library, string id)
    {
        library.CreateTrack(LibraryKit.Track(id, Source()));
        LibraryKit.Complete(library, id);
        _clock.Advance(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void Cleaning_up_never_takes_a_kept_song_or_one_with_a_persons_own_work_and_does_not_count_the_kept_ones()
    {
        using var library = Open(maxBytes: 0);
        string[] ids = Enumerable.Range(0, 7).Select(i => $"{i:x16}-htdemucs").ToArray();
        foreach (string id in ids) Split(library, id);
        library.SetKeep(ids[0], true);
        library.SetPinned(ids[1], true);
        Directory.CreateDirectory(Path.Combine(Folder(ids[2]), "parts"));
        File.WriteAllText(Path.Combine(Folder(ids[2]), "parts", "0123456789ab.wav"), "12345");
        Directory.CreateDirectory(Path.Combine(Folder(ids[3]), "mixes"));
        File.WriteAllText(Path.Combine(Folder(ids[3]), "mixes", "unknown"), "?");
        string newer = Path.Combine(Folder(ids[4]), "meta.json");
        File.WriteAllText(newer, File.ReadAllText(newer).Replace("\"format\":2", "\"format\":3"));
        Directory.CreateDirectory(Folder(Other));
        File.WriteAllText(Path.Combine(Folder(Other), "song.json"), "damaged");

        Assert.Equal(new[] { ids[6] }, library.Evict([ids[5]]));
        Assert.Equal(ids[..6], library.List().Select(t => t.Id).Order(StringComparer.Ordinal));
        Assert.True(Directory.Exists(Folder(Other)));
        Assert.True(library.TrackBytes(ids[2]) >= 5 + 5000 * 2 * 2 * 2);
        Assert.Equal(library.TrackBytes(ids[0]) + library.TrackBytes(ids[1]), library.KeptBytes());

        using var tight = Open(maxBytes: library.TotalBytes() - library.KeptBytes());
        Assert.Empty(tight.Evict()); // over the limit only when the kept ones are counted
    }

    [Theory]
    [InlineData("keep")]
    [InlineData("parts/0123456789ab.json")]
    [InlineData("writer.lock")]
    public void A_song_somebody_begins_to_keep_during_the_clean_up_comes_back_whole(string file)
    {
        using var library = Open(maxBytes: 0);
        Split(library, Id);
        Split(library, Other);
        library.BeforeLastLook = trash =>
        {
            if (!Path.GetFileName(trash).StartsWith(".trash-" + Id, StringComparison.Ordinal)) return;
            string path = Path.Combine(trash, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "");
            File.SetLastWriteTimeUtc(path, _clock.UtcNow.UtcDateTime);
        };
        Assert.Equal(new[] { Other }, library.Evict());
        Assert.Equal(SongState.Split, library.FindSong(Id)!.State);
        Assert.True(File.Exists(Path.Combine(Folder(), file)));
        Assert.Empty(Directory.GetDirectories(Path.Combine(Root, "songs"), ".*"));
    }

    [Fact]
    public void Leftovers_over_a_day_old_go_at_the_start_and_everything_else_stays()
    {
        using (var library = Open()) library.AddSong(new NewSong(Id, Source(), "T"));
        string parts = Path.Combine(Folder(), "parts");
        Directory.CreateDirectory(parts);
        string[] go = ["song.json.1.tmp", "parts/a.tmp", "parts/0123456789aa.wav"];
        string[] stay = ["parts/0123456789bb.wav", "parts/0123456789bb.json", "unknown", "source.mp3"];
        foreach (string f in go.Concat(stay)) File.WriteAllText(Path.Combine(Folder(), f), "x");
        var old = _clock.UtcNow.UtcDateTime.AddDays(-2);
        foreach (string f in go.Concat(stay)) File.SetLastWriteTimeUtc(Path.Combine(Folder(), f), old);
        File.WriteAllText(Path.Combine(Folder(), "young.tmp"), "x");
        string songs = Path.Combine(Root, "songs");
        foreach (string d in new[] { ".new-aaaaaaaaaaaa", ".new-bbbbbbbbbbbb", ".live-x", "not a song" }) Directory.CreateDirectory(Path.Combine(songs, d));
        Directory.SetLastWriteTimeUtc(Path.Combine(songs, ".new-aaaaaaaaaaaa"), old);
        Directory.SetLastWriteTimeUtc(Path.Combine(songs, ".live-x"), old);

        using (Open()) { }
        Assert.All(go, f => Assert.False(File.Exists(Path.Combine(Folder(), f)), f));
        Assert.All(stay.Append("young.tmp"), f => Assert.True(File.Exists(Path.Combine(Folder(), f)), f));
        Assert.Equal(new[] { ".live-x", ".new-bbbbbbbbbbbb", Id, "not a song" }, Directory.GetDirectories(songs).Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal));
    }

    // ------------------------------------------------------------------------------- replacing files

    [Fact]
    public void A_refused_rename_is_tried_again_and_only_a_lasting_refusal_fails()
    {
        var files = new Refusing();
        using var library = Open(files: files);
        library.CreateTrack(LibraryKit.Track(Id, Source()));
        files.Refusals = 3;
        library.WriteChunk(Id, 0, LibraryKit.Stems(2, 0, 1000, 1));
        Assert.Equal(0, files.Refusals);
        files.Refusals = int.MaxValue;
        Assert.Throws<UnauthorizedAccessException>(() => library.WriteChunk(Id, 1, LibraryKit.Stems(2, 1000, 1000, 1)));
        files.Refusals = 0;
        Assert.Equal(new[] { true, false, false, false, false }, library.Info(Id).ChunksReady);
        Assert.Empty(Directory.GetFiles(Folder(), "*.tmp"));
    }

    /// <summary>A drive on which renames are refused, as Windows does, or which is nearly full.</summary>
    private sealed class Refusing : PortableLibraryFiles
    {
        public int Refusals { get; set; }
        public long? Free { get; init; }

        public override void Replace(string temp, string target)
        {
            if (Refusals > 0)
            {
                Refusals--;
                throw new UnauthorizedAccessException("Access to the path is denied.");
            }
            base.Replace(temp, target);
        }

        public override long? FreeBytes(string folder) => Free ?? base.FreeBytes(folder);
    }

    // ----------------------------------------------------------------------------------------- decoder

    [Fact]
    public void An_unknown_decoder_is_not_taken_for_ffmpeg()
    {
        using var library = Open();
        library.CreateTrack(LibraryKit.Track(Id, Source()) with { Decoder = DecoderKind.BuiltIn });
        Assert.Equal(DecoderKind.BuiltIn, library.DecoderOf(Id));
        File.WriteAllText(Path.Combine(Folder(), "decoder"), "quantum\n");
        Assert.Equal(LibraryProblem.UnknownDecoder, Assert.Throws<SongLibraryException>(() => library.DecoderOf(Id)).Problem);
        Assert.Equal("quantum", library.FindSong(Id)!.Decoder);
    }
}
