using System.Security.Cryptography;
using System.Text.Json.Nodes;
using StemSplitter.Core.Library;

namespace LibraryProbe;

/// <summary>
/// The canonical description of a track both languages produce, so a test can compare them as plain JSON. The keys
/// are the web version's TrackInfo (<c>cache.info</c>) plus the on-disk facts. Chunk hashes are taken from the raw
/// <c>stems.i16</c> bytes, not through either library's reader; <c>read_chunk_sha256</c> is the SHA-256 of what the
/// library's own chunk reader returns (float32, planar, little endian). <c>library_peer.py</c> writes the same document.
/// </summary>
internal static class TrackDump
{
    public static JsonObject InfoJson(TrackInfo info) => new()
    {
        ["id"] = info.Id,
        ["title"] = info.Title,
        ["model"] = info.Model,
        ["sources"] = new JsonArray(info.Sources.Select(s => (JsonNode)JsonValue.Create(s)!).ToArray()),
        ["samplerate"] = info.SampleRate,
        ["channels"] = info.Channels,
        ["num_samples"] = info.NumSamples,
        ["duration"] = info.Duration,
        ["chunk_samples"] = info.ChunkSamples,
        ["num_chunks"] = info.NumChunks,
        ["chunks_ready"] = new JsonArray(info.ChunksReady.Select(r => (JsonNode)JsonValue.Create(r)!).ToArray()),
        ["complete"] = info.Complete,
    };

    public static JsonObject Track(StemLibrary library, string id)
    {
        var info = library.Info(id);
        var folder = Path.Combine(library.Root, id);
        var chunkHashes = new JsonArray();
        var readHashes = new JsonArray();
        using (var stems = new FileStream(Path.Combine(folder, LibraryFormat.StemsFile), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            for (int index = 0; index < info.NumChunks; index++)
            {
                if (!info.ChunksReady[index]) { chunkHashes.Add(null); readHashes.Add(null); continue; }
                var (start, end) = library.ChunkBounds(id, index);
                int n = (int)(end - start);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var bytes = new byte[n * 2];
                for (int row = 0; row < info.Sources.Count * info.Channels; row++)
                {
                    stems.Seek((row * info.NumSamples + start) * 2, SeekOrigin.Begin);
                    stems.ReadExactly(bytes);
                    hash.AppendData(bytes);
                }
                chunkHashes.Add(Convert.ToHexStringLower(hash.GetHashAndReset()));
                readHashes.Add(Convert.ToHexStringLower(SHA256.HashData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(library.ReadChunk(id, index).AsSpan()))));
            }
        }

        var source = Directory.GetFiles(folder, "source.*").Where(f => !f.EndsWith(".tmp", StringComparison.Ordinal)).OrderBy(f => f, StringComparer.Ordinal).First();
        JsonNode? peaks = null;
        if (library.HasPeaks(id))
        {
            var p = library.ReadPeaks(id);
            peaks = new JsonObject
            {
                ["buckets"] = p.Buckets,
                ["min"] = new JsonArray(p.Min.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray()),
                ["max"] = new JsonArray(p.Max.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray()),
            };
        }

        return new JsonObject
        {
            ["info"] = InfoJson(info),
            ["format"] = info.Format,
            ["kind"] = info.Kind == TrackKind.Capture ? "capture" : "file",
            ["pinned"] = info.Pinned,
            ["chunk_sha256"] = chunkHashes,
            ["read_chunk_sha256"] = readHashes,
            ["stems_file_sha256"] = FileHash(Path.Combine(folder, LibraryFormat.StemsFile)),
            ["source_file"] = Path.GetFileName(source),
            ["source_file_sha256"] = FileHash(source),
            ["peaks"] = peaks,
            ["lock"] = library.GetLockState(id).ToString().ToLowerInvariant(),
        };
    }

    private static string FileHash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
