using System.Security.Cryptography;
using System.Text.Json;
using StemSplitter.Core.Library;

namespace StemSplitter.Core.Tests;

/// <summary>The golden library from M3 (<c>native/golden/library</c>): C# must read what Python wrote, and write it back byte for byte.</summary>
public class GoldenLibraryTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly string _root;
    private readonly JsonElement _expected;

    public GoldenLibraryTests()
    {
        // Opening a track touches its used file, so the library is always opened from a copy.
        _root = _temp.Combine("library");
        LibraryKit.CopyDirectory(GoldenFiles.Dir("library"), _root);
        _expected = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(_root, "expected.json"))).RootElement.GetProperty("tracks").Clone();
    }

    public void Dispose() => _temp.Dispose();

    private IEnumerable<JsonProperty> Tracks => _expected.EnumerateObject();

    private static string ChunkHash(StemLibrary library, string id, int index)
    {
        var floats = library.ReadChunk(id, index);
        var bytes = new byte[floats.Length * 2];
        for (int i = 0; i < floats.Length; i++)
            System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2, 2), Int16Pcm.ToInt16(floats[i]));
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    [Fact]
    public void Lists_the_three_tracks_and_ignores_everything_else_in_the_root()
    {
        Directory.CreateDirectory(Path.Combine(_root, ".uploads"));
        using var library = new StemLibrary(_root);
        var ids = library.List().Select(t => t.Id).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(Tracks.Select(t => t.Name).OrderBy(x => x, StringComparer.Ordinal).ToArray(), ids);
    }

    [Fact]
    public void Every_track_matches_expected_json()
    {
        using var library = new StemLibrary(_root);
        foreach (var track in Tracks)
        {
            var info = library.Info(track.Name);
            var want = track.Value.GetProperty("info");
            Assert.Equal(want.GetProperty("id").GetString(), info.Id);
            Assert.Equal(want.GetProperty("title").GetString(), info.Title);
            Assert.Equal(want.GetProperty("model").GetString(), info.Model);
            Assert.Equal(want.GetProperty("sources").EnumerateArray().Select(e => e.GetString()!).ToArray(), info.Sources);
            Assert.Equal(want.GetProperty("samplerate").GetInt32(), info.SampleRate);
            Assert.Equal(want.GetProperty("channels").GetInt32(), info.Channels);
            Assert.Equal(want.GetProperty("num_samples").GetInt64(), info.NumSamples);
            Assert.Equal(want.GetProperty("duration").GetDouble(), info.Duration);
            Assert.Equal(want.GetProperty("chunk_samples").GetInt32(), info.ChunkSamples);
            Assert.Equal(want.GetProperty("num_chunks").GetInt32(), info.NumChunks);
            Assert.Equal(want.GetProperty("chunks_ready").EnumerateArray().Select(e => e.GetBoolean()).ToArray(), info.ChunksReady);
            Assert.Equal(want.GetProperty("complete").GetBoolean(), info.Complete);
            Assert.Equal(track.Value.GetProperty("format").GetInt32(), info.Format);
            Assert.Equal(track.Value.GetProperty("pinned").GetBoolean(), info.Pinned);
            Assert.Equal(track.Value.GetProperty("kind").GetString() == "capture" ? TrackKind.Capture : TrackKind.File, info.Kind);
        }
    }

    [Fact]
    public void Every_ready_chunk_hashes_to_expected_json_and_the_rest_are_not_readable()
    {
        using var library = new StemLibrary(_root);
        foreach (var track in Tracks)
        {
            var hashes = track.Value.GetProperty("chunk_sha256").EnumerateArray().ToArray();
            for (int i = 0; i < hashes.Length; i++)
            {
                if (hashes[i].ValueKind == JsonValueKind.Null)
                    Assert.Throws<ChunkNotReadyException>(() => library.ReadChunk(track.Name, i));
                else
                    Assert.Equal(hashes[i].GetString(), ChunkHash(library, track.Name, i));
            }
        }
    }

    [Fact]
    public void File_track_ids_are_the_hash_of_their_source()
    {
        using var library = new StemLibrary(_root);
        foreach (var track in Tracks.Where(t => !t.Name.StartsWith("live", StringComparison.Ordinal)))
        {
            Assert.Equal(track.Name, StemLibrary.TrackIdForFile(library.SourcePath(track.Name), "htdemucs"));
            Assert.StartsWith(track.Value.GetProperty("source_file_sha256").GetString()![..16], track.Name, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Reading_touches_used_and_never_rewrites_meta_json()
    {
        var metaFiles = Tracks.ToDictionary(t => t.Name, t => Path.Combine(_root, t.Name, "meta.json"));
        var before = metaFiles.ToDictionary(p => p.Key, p => File.ReadAllBytes(p.Value));
        var used = Path.Combine(_root, "d200c7b3b7603a6b-htdemucs", "used");
        File.SetLastWriteTimeUtc(used, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        using (var library = new StemLibrary(_root))
        {
            library.List();
            library.ReadChunk("d200c7b3b7603a6b-htdemucs", 0);
        }

        foreach (var (id, path) in metaFiles) Assert.Equal(before[id], File.ReadAllBytes(path));
        Assert.True(File.GetLastWriteTimeUtc(used) > DateTime.UtcNow.AddMinutes(-1));
    }

    [Fact]
    public void Peaks_match_what_numpy_computed()
    {
        using var library = new StemLibrary(_root);
        foreach (var track in Tracks)
        {
            var wav = ReadSourceWav(library.SourcePath(track.Name));
            var got = PeaksCalculator.Compute(wav);
            var want = library.ReadPeaks(track.Name);
            Assert.Equal(want.Buckets, got.Buckets);
            Assert.Equal(want.Min, got.Min);
            Assert.Equal(want.Max, got.Max);
        }
    }

    /// <summary>The golden source.wav: 16-bit stereo, 44-byte header. Divided by 32768 as the generator does.</summary>
    private static StemSplitter.Core.Audio.AudioBuffer ReadSourceWav(string path)
    {
        var bytes = File.ReadAllBytes(path);
        int n = (bytes.Length - 44) / 4;
        var wav = new StemSplitter.Core.Audio.AudioBuffer(2, n);
        for (int i = 0; i < n; i++)
            for (int c = 0; c < 2; c++)
                wav.Channel(c)[i] = System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(44 + (i * 2 + c) * 2, 2)) / 32768f;
        return wav;
    }

    [Theory]
    [InlineData("d200c7b3b7603a6b-htdemucs")]
    [InlineData("live7f3a9c1e5b20-htdemucs")]
    public void Complete_tracks_round_trip_to_the_same_bytes(string id)
    {
        using var source = new StemLibrary(_root);
        var info = source.Info(id);
        var want = Tracks.First(t => t.Name == id).Value.GetProperty("stems_file_sha256").GetString();

        using var target = new StemLibrary(_temp.Combine("copy"));
        target.CreateTrack(new NewTrack(id, info.Title, info.Model, info.Sources, info.NumSamples, source.SourcePath(id), info.ChunkSamples, info.Kind, info.Pinned));
        for (int i = 0; i < info.NumChunks; i++) target.WriteChunk(id, i, source.ReadChunk(id, i));

        Assert.True(target.Info(id).Complete);
        Assert.Equal(want, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(_temp.Combine("copy"), id, "stems.i16")))));
    }

    [Fact]
    public void The_partial_track_round_trips_its_ready_chunks_and_leaves_the_rest_zero()
    {
        const string id = "b24ea0388a87045d-htdemucs";
        using var source = new StemLibrary(_root);
        var info = source.Info(id);
        using var target = new StemLibrary(_temp.Combine("copy"));
        target.CreateTrack(new NewTrack(id, info.Title, info.Model, info.Sources, info.NumSamples, source.SourcePath(id), info.ChunkSamples));
        var hashes = Tracks.First(t => t.Name == id).Value.GetProperty("chunk_sha256").EnumerateArray().ToArray();
        for (int i = 0; i < info.NumChunks; i++)
            if (info.ChunksReady[i]) target.WriteChunk(id, i, source.ReadChunk(id, i));

        for (int i = 0; i < info.NumChunks; i++)
        {
            Assert.Equal(info.ChunksReady[i], target.Info(id).ChunksReady[i]);
            if (info.ChunksReady[i]) Assert.Equal(hashes[i].GetString(), ChunkHash(target, id, i));
        }
        Assert.False(target.Info(id).Complete);
    }

    [Fact]
    public void Rewriting_meta_keeps_unknown_keys_and_does_not_invent_format_or_kind()
    {
        // The partial track carries an unknown key. The complete one is format 1: no format, kind or pinned.
        using (var library = new StemLibrary(_root))
        {
            const string partial = "b24ea0388a87045d-htdemucs";
            var (start, end) = library.ChunkBounds(partial, 2);
            library.WriteChunk(partial, 2, LibraryKit.Stems(4, start, (int)(end - start), 1));
            using var raw = JsonDocument.Parse(library.RawMeta(partial));
            Assert.Equal(7, raw.RootElement.GetProperty("x_unknown").GetProperty("n").GetInt32());
            Assert.Equal(2, raw.RootElement.GetProperty("format").GetInt32());
            Assert.True(JsonDocument.Parse(File.ReadAllBytes(Path.Combine(_root, partial, "meta.json"))).RootElement.GetProperty("chunks_ready")[2].GetBoolean());

            const string legacy = "d200c7b3b7603a6b-htdemucs";
            library.SetPinned(legacy, true);
        }
        var legacyMeta = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(_root, "d200c7b3b7603a6b-htdemucs", "meta.json"))).RootElement;
        Assert.True(legacyMeta.GetProperty("pinned").GetBoolean());
        Assert.False(legacyMeta.TryGetProperty("format", out _));
        Assert.False(legacyMeta.TryGetProperty("kind", out _));
    }
}
