using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace StemSplitter.Core.Library;

/// <summary>
/// A parsed <c>meta.json</c>. The raw JSON object is kept so that a rewrite writes back every key it read, including
/// ones this version does not know (<c>docs/library-format.md</c>: unknown keys MUST be preserved).
/// </summary>
internal sealed class TrackMeta
{
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    private TrackMeta(JsonObject raw) => Raw = raw;

    public JsonObject Raw { get; }
    public string Id { get; private set; } = "";
    public string Title { get; private set; } = "";
    public string Model { get; private set; } = "";
    public string[] Sources { get; private set; } = Array.Empty<string>();
    public int SampleRate { get; private set; }
    public int Channels { get; private set; }
    public long NumSamples { get; private set; }
    public int ChunkSamples { get; private set; }
    public int NumChunks { get; private set; }
    public bool[] ChunksReady { get; private set; } = Array.Empty<bool>();
    public string SourceExt { get; private set; } = ".bin";
    public double Created { get; private set; }
    public double LastUsed { get; set; }

    /// <summary>1 when the key is absent.</summary>
    public int Format => TryGetLong(Raw["format"], out long f) ? (int)f : 1;

    public TrackKind Kind => Raw["kind"] is JsonValue v && v.TryGetValue<string>(out var k) && k == "capture" ? TrackKind.Capture : TrackKind.File;

    public bool Pinned => Raw["pinned"] is JsonValue v && v.TryGetValue<bool>(out var p) && p;

    /// <summary>A format newer than this code knows: readable, but must not be modified.</summary>
    public bool IsReadOnly => Format > LibraryFormat.FormatVersion;

    public (long Start, long End) Bounds(int index)
    {
        if ((uint)index >= (uint)NumChunks) throw new ArgumentOutOfRangeException(nameof(index), $"chunk {index} out of range for {Id}");
        long start = (long)index * ChunkSamples;
        return (start, Math.Min(start + ChunkSamples, NumSamples));
    }

    /// <summary>The full size of <c>stems.i16</c>.</summary>
    public long StemsBytes => (long)Sources.Length * Channels * NumSamples * 2;

    public bool IsComplete => Array.TrueForAll(ChunksReady, r => r);

    public TrackInfo ToInfo(string? title = null) => new(
        Id, title ?? Title, Model, Sources.ToArray(), SampleRate, Channels, NumSamples, ChunkSamples, NumChunks,
        (bool[])ChunksReady.Clone(), Kind, Pinned, Format, Created);

    /// <summary>Sets <c>pinned</c> (the one key a process may change on a track it did not create).</summary>
    public void SetPinned(bool pinned) => Raw["pinned"] = pinned;

    /// <summary>Writes the typed fields back into the raw object and returns the compact UTF-8 JSON.</summary>
    public byte[] Serialize()
    {
        var ready = new JsonArray();
        foreach (var r in ChunksReady) ready.Add(r);
        Raw["chunks_ready"] = ready;
        Raw["last_used"] = LastUsed;
        return Encoding.UTF8.GetBytes(Raw.ToJsonString(WriteOptions));
    }

    /// <summary>Builds the meta of a track being created. Every flag is false.</summary>
    public static TrackMeta CreateNew(NewTrack track, string sourceExt, double now)
    {
        int numChunks = checked((int)((track.NumSamples + track.ChunkSamples - 1) / track.ChunkSamples));
        var raw = new JsonObject
        {
            ["id"] = track.Id,
            ["title"] = track.Title,
            ["model"] = track.Model,
            ["sources"] = new JsonArray(track.Sources.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray()),
            ["samplerate"] = track.SampleRate,
            ["channels"] = track.Channels,
            ["num_samples"] = track.NumSamples,
            ["chunk_samples"] = track.ChunkSamples,
            ["num_chunks"] = numChunks,
            ["chunks_ready"] = new JsonArray(Enumerable.Range(0, numChunks).Select(_ => (JsonNode?)JsonValue.Create(false)).ToArray()),
            ["source_ext"] = sourceExt,
            ["created"] = now,
            ["last_used"] = now,
            ["format"] = LibraryFormat.FormatVersion,
            ["kind"] = track.Kind == TrackKind.Capture ? "capture" : "file",
            ["pinned"] = track.Pinned,
        };
        // Round-trip through bytes so every value is backed by parsed JSON, exactly as when read from disk.
        return Parse(Encoding.UTF8.GetBytes(raw.ToJsonString(WriteOptions)), track.Id)
            ?? throw new InvalidOperationException("the new track's meta is not valid");
    }

    /// <summary>Parses <c>meta.json</c> bytes. Null when it is not a usable meta for this folder name.</summary>
    public static TrackMeta? Parse(ReadOnlySpan<byte> json, string folderName)
    {
        try
        {
            return Parse(JsonNode.Parse(json.ToArray()) as JsonObject, folderName);
        }
        catch (Exception e) when (e is JsonException or ArgumentException) // a key twice is an ArgumentException
        {
            return null;
        }
    }

    private static TrackMeta? Parse(JsonObject? raw, string folderName)
    {
        if (raw is null) return null;
        try
        {
            var meta = new TrackMeta(raw);
            meta.Id = GetString(raw["id"]) ?? "";
            if (meta.Id != folderName) return null;
            meta.Title = GetString(raw["title"]) ?? "";
            meta.Model = GetString(raw["model"]) ?? "";
            if (raw["sources"] is not JsonArray sources) return null;
            meta.Sources = sources.Select(s => GetString(s) ?? throw new FormatException()).ToArray();
            if (meta.Sources.Length == 0) return null;
            if (!TryGetLong(raw["samplerate"], out long rate) || !TryGetLong(raw["channels"], out long channels)) return null;
            if (!TryGetLong(raw["num_samples"], out long samples) || !TryGetLong(raw["chunk_samples"], out long chunk)) return null;
            if (!TryGetLong(raw["num_chunks"], out long numChunks)) return null;
            if (rate <= 0 || channels <= 0 || samples <= 0 || chunk <= 0 || chunk > int.MaxValue) return null;
            if (numChunks != (samples + chunk - 1) / chunk) return null;
            meta.SampleRate = (int)rate;
            meta.Channels = (int)channels;
            meta.NumSamples = samples;
            meta.ChunkSamples = (int)chunk;
            meta.NumChunks = (int)numChunks;
            if (raw["chunks_ready"] is not JsonArray flags || flags.Count != numChunks) return null;
            meta.ChunksReady = flags.Select(f => f is JsonValue v && v.TryGetValue<bool>(out var b) ? b : throw new FormatException()).ToArray();
            meta.SourceExt = GetString(raw["source_ext"]) ?? ".bin";
            meta.Created = GetDouble(raw["created"]);
            meta.LastUsed = GetDouble(raw["last_used"]);
            return meta;
        }
        catch (Exception e) when (e is FormatException or InvalidOperationException or KeyNotFoundException or OverflowException)
        {
            return null;
        }
    }

    private static string? GetString(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static double GetDouble(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<double>(out var d) ? d : 0.0;

    private static bool TryGetLong(JsonNode? node, out long value)
    {
        value = 0;
        if (node is not JsonValue v) return false;
        if (v.TryGetValue<long>(out value)) return true;
        if (v.TryGetValue<double>(out double d) && d == Math.Floor(d) && Math.Abs(d) < 9e15)
        {
            value = (long)d;
            return true;
        }
        return false;
    }
}
