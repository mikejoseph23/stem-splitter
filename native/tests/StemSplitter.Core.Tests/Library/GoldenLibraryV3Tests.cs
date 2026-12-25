using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using StemSplitter.Core.Library;

namespace StemSplitter.Core.Tests;

/// <summary>The format 3 test libraries (<c>native/golden/library-v3</c>): everything <c>expected.json</c> says a reader must find.</summary>
public class GoldenLibraryV3Tests : IDisposable
{
    private readonly TempDir _temp = new("stem-v3");
    private readonly JsonElement _expected;

    public GoldenLibraryV3Tests()
    {
        LibraryKit.CopyDirectory(GoldenFiles.Dir("library-v3"), _temp.Path);
        _expected = JsonDocument.Parse(File.ReadAllBytes(_temp.Combine("expected.json"))).RootElement.Clone();
    }

    public void Dispose() => _temp.Dispose();

    private StemLibrary Open(string name) => new(_temp.Combine(name), new StemLibraryOptions { Layout = LibraryLayout.Shared });

    private static string Sha(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static string? Str(JsonElement e) => e.ValueKind == JsonValueKind.Null ? null : e.GetString();

    [Fact]
    public void Every_library_opens_and_lists_as_expected()
    {
        foreach (var want in _expected.GetProperty("libraries").EnumerateObject())
        {
            using var library = Open(want.Name);
            Assert.Equal(want.Value.GetProperty("open").GetString() switch
            {
                "read_write" => LibraryAccess.ReadWrite,
                "read_only" => LibraryAccess.ReadOnly,
                "too_new" => LibraryAccess.TooNew,
                _ => LibraryAccess.Unreadable,
            }, library.Access);
            var ids = want.Value.GetProperty("songs").EnumerateObject().Select(s => s.Name).Order(StringComparer.Ordinal).ToList();
            Assert.Equal(ids, library.Songs().Select(s => s.Id).Order(StringComparer.Ordinal));
            foreach (var hidden in want.Value.GetProperty("hidden").EnumerateObject())
                Assert.Equal(hidden.Value.GetString() == "damaged" ? SongState.Damaged : null, library.FindSong(hidden.Name)?.State);

            // Stem Splitter's own list: what is split at least in part.
            var split = want.Value.GetProperty("songs").EnumerateObject().Where(s => s.Value.GetProperty("split").ValueKind != JsonValueKind.Null).Select(s => s.Name);
            Assert.Equal(split.Order(StringComparer.Ordinal), library.List().Select(t => t.Id).Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public void Every_song_reads_as_expected()
    {
        foreach (var lib in _expected.GetProperty("libraries").EnumerateObject())
        {
            using var library = Open(lib.Name);
            foreach (var entry in lib.Value.GetProperty("songs").EnumerateObject()) Check(library, entry.Name, entry.Value);
        }
    }

    [Fact]
    public void An_original_is_stored_and_titled_by_its_name()
    {
        int n = 0;
        using var library = new StemLibrary(_temp.Combine("new"), new StemLibraryOptions { Layout = LibraryLayout.Shared });
        string source = LibraryKit.WriteSource(_temp.Path, "x", "audio");
        foreach (var want in _expected.GetProperty("file_names").EnumerateArray())
        {
            string id = $"{n++:x16}-htdemucs", name = want.GetProperty("source_name").GetString()!;
            library.AddSong(new NewSong(id, source, "T", SourceName: name));
            Assert.Equal((want.GetProperty("source_file").GetString(), name), (library.FindSong(id)!.SourceFile, library.FindSong(id)!.SourceName));
            string described = Path.Combine(library.SongFolder(id), "song.json");
            File.WriteAllText(described, File.ReadAllText(described).Replace("\"title\":\"T\",", ""));
            Assert.Equal(want.GetProperty("title").GetString(), library.FindSong(id)!.Title);
        }
        Assert.True(n > 10);
    }

    private static SongState State(JsonElement e) => e.GetString() switch
    {
        "added" => SongState.Added,
        "partly_split" => SongState.PartlySplit,
        "split" => SongState.Split,
        "splitting" => SongState.Splitting,
        var other => throw new InvalidDataException(other),
    };

    private static void Check(StemLibrary library, string id, JsonElement want)
    {
        var song = library.FindSong(id);
        Assert.NotNull(song);
        string folder = library.SongFolder(id);
        Assert.Equal(State(want.GetProperty("state")), song.State);
        Assert.Equal(Str(want.GetProperty("title")), song.Title); // ordinal: a decomposed accent stays one
        Assert.Equal(Str(want.GetProperty("artist")), song.Artist);
        Assert.Equal(Str(want.GetProperty("source_name")), song.SourceName);
        Assert.Equal(Str(want.GetProperty("added_by")), song.AddedBy);
        Assert.Equal(want.GetProperty("created").GetDouble(), song.Created);
        Assert.Equal(want.GetProperty("kept").GetBoolean(), song.Kept);
        Assert.Equal(Str(want.GetProperty("source_file")), song.SourceFile);
        if (song.SourceFile is not null)
        {
            Assert.Equal(want.GetProperty("source_sha256").GetString(), Sha(File.ReadAllBytes(Path.Combine(folder, song.SourceFile))));
            Assert.Equal(Path.Combine(folder, song.SourceFile), library.SourcePath(id));
        }
        Assert.Equal(want.GetProperty("can_split").GetBoolean(), song.CanSplit);
        Assert.Equal(want.GetProperty("length_samples") is { ValueKind: JsonValueKind.Number } n ? n.GetInt64() : null, song.LengthSamples);
        Assert.Equal(want.GetProperty("decoder").GetString(), song.Decoder);

        var split = want.GetProperty("split");
        Assert.Equal(split.ValueKind == JsonValueKind.Null, song.Split is null);
        if (song.Split is { } track)
        {
            Assert.Equal(split.GetProperty("format").GetInt32(), track.Format);
            Assert.Equal(split.GetProperty("kind").GetString() == "capture" ? TrackKind.Capture : TrackKind.File, track.Kind);
            Assert.Equal(split.GetProperty("may_modify").GetBoolean(), !track.IsNewer);
            Assert.Equal(split.GetProperty("sources").EnumerateArray().Select(s => s.GetString()), track.Sources);
            Assert.Equal(split.GetProperty("num_samples").GetInt64(), track.NumSamples);
            Assert.Equal(split.GetProperty("chunk_samples").GetInt32(), track.ChunkSamples);
            Assert.Equal(split.GetProperty("chunks_ready").EnumerateArray().Select(r => r.GetBoolean()), track.ChunksReady);
            var hashes = split.GetProperty("chunk_sha256").EnumerateArray().Select(Str).ToList();
            for (int i = 0; i < hashes.Count; i++)
            {
                if (hashes[i] is null) Assert.Throws<ChunkNotReadyException>(() => library.ReadChunk(id, i));
                else Assert.Equal(hashes[i], Sha(MemoryMarshal.AsBytes<short>(library.ReadChunk(id, i).Select(Int16Pcm.ToInt16).ToArray())));
            }
        }

        var inputs = PartMixer.InputsOf(song, folder);
        var parts = want.GetProperty("parts").EnumerateArray().ToList();
        Assert.Equal(parts.Count, song.Parts.Count);
        foreach (var (part, wanted) in song.Parts.Zip(parts))
        {
            Assert.Equal(wanted.GetProperty("id").GetString(), part.Id);
            Assert.Equal(wanted.GetProperty("name").GetString(), part.Name);
            Assert.Equal(wanted.GetProperty("start").GetInt64(), part.Start);
            Assert.Equal(wanted.GetProperty("frames").GetInt64(), part.Frames);
            Assert.Equal(wanted.GetProperty("created").GetDouble(), part.Created);
            var samples = new short[part.Frames * 2];
            inputs.Single(i => i.Key == "part:" + part.Id).Read(0, samples);
            Assert.Equal(wanted.GetProperty("sha256").GetString(), Sha(MemoryMarshal.AsBytes<short>(samples)));
        }
        Assert.Equal(want.GetProperty("ignored_parts").EnumerateArray().Select(Str), song.IgnoredParts);

        var mixes = want.GetProperty("mixes").EnumerateArray().ToList();
        Assert.Equal(mixes.Select(m => m.GetProperty("id").GetString()), song.Mixes.Select(m => m.Id));
        foreach (var (mix, wanted) in song.Mixes.Zip(mixes))
        {
            Assert.Equal(wanted.GetProperty("name").GetString(), mix.Name);
            Assert.Equal(wanted.GetProperty("created").GetDouble(), mix.Created);
            CheckGains(wanted.GetProperty("gains"), inputs, PartMixer.GainsFor(inputs, mix));
            Assert.Equal(wanted.GetProperty("unused_levels").EnumerateArray().Select(Str), mix.Levels.Keys.Except(inputs.Select(i => i.Key)).Order(StringComparer.Ordinal));
        }
        Assert.Equal(want.GetProperty("ignored_mixes").EnumerateArray().Select(Str), song.IgnoredMixes);
    }

    private static void CheckGains(JsonElement want, IReadOnlyList<MixInput> inputs, IReadOnlyList<double> gains)
    {
        Assert.Equal(want.EnumerateObject().Select(g => g.Name).Order(StringComparer.Ordinal), inputs.Select(i => i.Key).Order(StringComparer.Ordinal));
        for (int i = 0; i < inputs.Count; i++)
        {
            double expected = want.GetProperty(inputs[i].Key).GetDouble();
            Assert.InRange(gains[i], expected * (1 - 1e-12), expected * (1 + 1e-12));
        }
    }

    [Fact]
    public void A_live_lock_means_splitting_and_one_61_seconds_old_does_not()
    {
        using var library = Open("main");
        foreach (var entry in _expected.GetProperty("libraries").GetProperty("main").GetProperty("songs").EnumerateObject())
        {
            string file = Path.Combine(library.SongFolder(entry.Name), "writer.lock");
            File.WriteAllText(file, "{}");
            Assert.Equal(State(entry.Value.GetProperty("state_with_live_lock")), library.FindSong(entry.Name)!.State);
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(-61));
            Assert.Equal(State(entry.Value.GetProperty("state")), library.FindSong(entry.Name)!.State);
        }
    }

    [Fact]
    public void Every_reference_mix_is_within_the_tolerance()
    {
        using var library = Open("main");
        double tolerance = _expected.GetProperty("mix_tolerance").GetDouble();
        foreach (var want in _expected.GetProperty("mix_sections").EnumerateArray())
        {
            string id = want.GetProperty("song").GetString()!, name = want.GetProperty("name").GetString()!;
            var song = library.FindSong(id)!;
            var inputs = PartMixer.InputsOf(song, library.SongFolder(id));
            var gains = PartMixer.GainsFor(inputs, Str(want.GetProperty("mix")) is { } mix ? song.Mixes.Single(m => m.Id == mix) : null);
            CheckGains(want.GetProperty("gains"), inputs, gains);

            int count = want.GetProperty("count").GetInt32();
            var left = new float[count];
            var right = new float[count];
            PartMixer.Mix(inputs, gains, want.GetProperty("start").GetInt64(), left, right);
            var reference = MemoryMarshal.Cast<byte, float>(File.ReadAllBytes(_temp.Combine(want.GetProperty("file").GetString()!)));
            Assert.Equal(2 * count, reference.Length);
            for (int i = 0; i < count; i++)
            {
                Assert.True(Math.Abs(left[i] - reference[i]) <= tolerance, $"{name}: left {i}");
                Assert.True(Math.Abs(right[i] - reference[count + i]) <= tolerance, $"{name}: right {i}");
            }
        }
    }
}
