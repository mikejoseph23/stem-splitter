using System.Security.Cryptography;
using System.Text.Json;
using StemSplitter.Core.Library;

namespace StemSplitter.Conformance;

/// <summary>A small track both languages are asked to build, and what it must look like afterwards.</summary>
internal sealed record Shape(int Stems, long Samples, int Chunk, string Ready, int Seed, bool Peaks = false, string Kind = "file", bool Pinned = false)
{
    public int NumChunks => (int)((Samples + Chunk - 1) / Chunk);

    /// <summary>The options of a create or write command.</summary>
    public object?[] CreateOptions() =>
        ["stems", Stems, "samples", Samples, "chunk", Chunk, "ready", Ready, "seed", Seed, "peaks", Peaks, "kind", Kind, "pinned", Pinned];

    public IReadOnlyList<int> ReadyChunks() => Ready switch
    {
        "all" => Enumerable.Range(0, NumChunks).ToList(),
        "none" => new List<int>(),
        _ => Ready.Split(',', StringSplitOptions.RemoveEmptyEntries).SelectMany(p =>
        {
            var r = p.Split('-');
            return r.Length == 2 ? Enumerable.Range(int.Parse(r[0]), int.Parse(r[1]) - int.Parse(r[0]) + 1) : [int.Parse(p)];
        }).ToList(),
    };

    /// <summary>The value of one sample, by the formula both programs use (<c>Formula.cs</c>, <c>library_peer.py</c>).</summary>
    public static float Value(int seed, int stem, int channel, long sample) => (((seed * 7L + stem * 13 + channel * 5 + sample) % 200) - 100) / 250f;

    /// <summary>The SHA-256 of each chunk's raw int16 bytes, computed here, or null for a chunk that should not be ready.</summary>
    public string?[] ExpectedChunkHashes()
    {
        var ready = ReadyChunks().ToHashSet();
        var hashes = new string?[NumChunks];
        for (int index = 0; index < NumChunks; index++)
        {
            if (!ready.Contains(index)) continue;
            long start = index * (long)Chunk, end = Math.Min(start + Chunk, Samples);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var bytes = new byte[(end - start) * 2];
            for (int stem = 0; stem < Stems; stem++)
                for (int channel = 0; channel < 2; channel++)
                {
                    for (long i = 0; i < end - start; i++)
                        BitConverter.TryWriteBytes(bytes.AsSpan((int)i * 2, 2), Int16Pcm.ToInt16(Value(Seed, stem, channel, start + i)));
                    hash.AppendData(bytes);
                }
            hashes[index] = Convert.ToHexStringLower(hash.GetHashAndReset());
        }
        return hashes;
    }
}

internal static class Json
{
    /// <summary>Structural equality: numbers by value (the two languages format floats differently), objects by key.</summary>
    public static bool Same(JsonElement a, JsonElement b)
    {
        if (a.ValueKind != b.ValueKind)
            return a.ValueKind is JsonValueKind.True or JsonValueKind.False && b.ValueKind is JsonValueKind.True or JsonValueKind.False && a.GetBoolean() == b.GetBoolean();
        switch (a.ValueKind)
        {
            case JsonValueKind.Object:
                var left = a.EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
                var right = b.EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
                return left.Count == right.Count && left.All(kv => right.TryGetValue(kv.Key, out var other) && Same(kv.Value, other));
            case JsonValueKind.Array:
                var xs = a.EnumerateArray().ToList();
                var ys = b.EnumerateArray().ToList();
                return xs.Count == ys.Count && xs.Zip(ys).All(p => Same(p.First, p.Second));
            case JsonValueKind.Number:
                return a.GetDouble() == b.GetDouble();
            case JsonValueKind.String:
                return a.GetString() == b.GetString();
            default:
                return true; // null, true, false (same kind)
        }
    }

    /// <summary>A dump without its lock state, which depends on who is asking.</summary>
    public static JsonElement Comparable(JsonElement dump)
    {
        var o = dump.EnumerateObject().Where(p => p.Name != "lock").ToDictionary(p => p.Name, p => p.Value);
        return JsonSerializer.SerializeToElement(o);
    }

    public static string?[] Strings(JsonElement array) =>
        array.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.Null ? null : e.GetString()).ToArray();
}
