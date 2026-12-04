using System.Text.Json;

namespace StemSplitter.Core.Models;

/// <summary>
/// The kinds of region a template mapping holds (<c>docs/model-template-spike.md</c>, section 2; <see cref="Transpose"/> from
/// <c>docs/onnx-engine-spike.md</c>, "Option 3").
/// </summary>
public enum TemplateRegionKind
{
    /// <summary>A whole tensor, unchanged apart from float16 to float32.</summary>
    Identity,

    /// <summary>A contiguous part of one tensor (the cross-attention <c>q</c> and <c>kv</c> halves).</summary>
    Slice,

    /// <summary>A strided gather followed by float32 multiplies (<c>freq_emb</c>, folded by coremltools).</summary>
    Fold,

    /// <summary>A small contiguous tensor written inside <c>model.mlmodel</c> as packed float32.</summary>
    Inline,

    /// <summary>
    /// A strided gather with no multiplies: a tensor, or part of one, stored transposed (the <c>MatMul</c> weights of
    /// the linear layers in the ONNX export). Any gather that is not one contiguous run.
    /// </summary>
    Transpose,
}

/// <summary>
/// Where a region's values come from: <c>dest[i0, i1, ...] = src[Base + sum(ik * Strides[k])]</c> in row-major order
/// of <see cref="Shape"/>.
/// </summary>
/// <param name="Shape">The destination's shape; its product is the region's value count.</param>
/// <param name="Strides">Source element strides per destination axis, never negative.</param>
/// <param name="Base">Source element index of the first value.</param>
public sealed record TemplateGather(IReadOnlyList<int> Shape, IReadOnlyList<long> Strides, long Base)
{
    /// <summary>A one-axis gather with stride 1: a contiguous run of the source.</summary>
    public bool IsContiguous => Shape.Count == 1 && Strides[0] == 1;

    /// <summary>The largest source index the gather reads.</summary>
    public long MaxIndex
    {
        get
        {
            long max = Base;
            for (int a = 0; a < Shape.Count; a++) max += (Shape[a] - 1L) * Strides[a];
            return max;
        }
    }
}

/// <summary>One region of a template file that a checkpoint tensor fills.</summary>
/// <param name="Kind">One of the four kinds; its shape rules are checked when the mapping is read.</param>
/// <param name="File">Path inside the package, <c>/</c> separated (for example <c>Data/com.apple.CoreML/weights/weight.bin</c>).</param>
/// <param name="Offset">Byte offset in that file.</param>
/// <param name="Count">Float32 values written (4 bytes each).</param>
/// <param name="Storage">The checkpoint zip entry holding the source tensor (float16, little-endian, contiguous).</param>
/// <param name="Gather">How the source is read.</param>
/// <param name="Multipliers">Float32 factors applied in order after the widening (only a fold has any).</param>
/// <param name="Key">The checkpoint's state key, for messages; optional.</param>
public sealed record TemplateRegion(
    TemplateRegionKind Kind, string File, long Offset, int Count, string Storage, TemplateGather Gather,
    IReadOnlyList<float> Multipliers, string? Key)
{
    /// <summary>Bytes the region covers.</summary>
    public long Length => 4L * Count;

    /// <summary>A name for messages.</summary>
    public string Label => Key is null ? $"the region at {Offset} of {File}" : $"{Key} (at {Offset} of {File})";
}

/// <summary>A pinned input of the mapping: a file name, its SHA-256 and its size.</summary>
public sealed record TemplatePin(string Name, string Sha256, long Size);

/// <summary>
/// The weight mapping of a template (format 1, written by <c>scripts/make_template.py</c>; the format is described in
/// <c>scripts/fill_template.py</c>). It says which checkpoint tensor fills which region of the template and how.
/// </summary>
/// <param name="Format">1.</param>
/// <param name="Package">The package directory's name, also the template zip's single top-level folder.</param>
/// <param name="Checkpoint">The checkpoint the mapping was made for.</param>
/// <param name="Template">The template zip it belongs to, when the mapping names it.</param>
/// <param name="Regions">Every region, in mapping order.</param>
public sealed record TemplateMapping(int Format, string Package, TemplatePin Checkpoint, TemplatePin? Template, IReadOnlyList<TemplateRegion> Regions)
{
    /// <summary>The only format this build reads.</summary>
    public const int CurrentFormat = 1;

    /// <summary>The largest rank a gather may have.</summary>
    public const int MaxRank = 8;

    /// <summary>Reads and checks a mapping. Throws <see cref="InvalidDataException"/> with a readable message.</summary>
    public static TemplateMapping Parse(ReadOnlySpan<byte> json)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json.ToArray()); }
        catch (JsonException ex) { throw new InvalidDataException($"The model template mapping is not valid JSON: {ex.Message}", ex); }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw Bad("it is not a JSON object");
            int format = Int(root, "format", "the mapping");
            if (format != CurrentFormat) throw Bad($"it has format {format}; this app reads format {CurrentFormat}");
            string package = Str(root, "package", "the mapping");
            if (!ModelManifestParser.IsSafeFileName(package)) throw Bad($"the package name \"{package}\" is not a plain name");
            var checkpoint = Pin(root, "checkpoint", sizeRequired: true) ?? throw Bad("it names no checkpoint");
            var template = root.TryGetProperty("template", out _) ? Pin(root, "template", sizeRequired: false) : null;

            if (!root.TryGetProperty("regions", out var regionsEl) || regionsEl.ValueKind != JsonValueKind.Array || regionsEl.GetArrayLength() == 0)
                throw Bad("it has no regions");
            var regions = new List<TemplateRegion>(regionsEl.GetArrayLength());
            int n = 0;
            foreach (var r in regionsEl.EnumerateArray()) regions.Add(ParseRegion(r, ++n));
            CheckOverlaps(regions);
            return new TemplateMapping(format, package, checkpoint, template, regions);
        }
    }

    private static TemplateRegion ParseRegion(JsonElement r, int n)
    {
        string where = $"region {n}";
        if (r.ValueKind != JsonValueKind.Object) throw Bad($"{where} is not an object");
        string kindText = Str(r, "kind", where);
        TemplateRegionKind kind = kindText switch
        {
            "identity" => TemplateRegionKind.Identity,
            "slice" => TemplateRegionKind.Slice,
            "fold" => TemplateRegionKind.Fold,
            "inline" => TemplateRegionKind.Inline,
            "transpose" => TemplateRegionKind.Transpose,
            _ => throw Bad($"{where} has the kind \"{kindText}\", which this app does not know"),
        };
        string file = Str(r, "file", where);
        if (!IsSafeRelativePath(file)) throw Bad($"{where} names the file \"{file}\", which is not a plain path inside the package");
        long offset = Long(r, "offset", where);
        int count = Int(r, "count", where);
        if (offset < 0 || count <= 0) throw Bad($"{where} needs a non-negative offset and a positive count");
        string storage = Str(r, "storage", where);
        if (!IsSafeRelativePath(storage)) throw Bad($"{where} names the storage \"{storage}\", which is not a plain zip entry name");
        string? key = r.TryGetProperty("key", out var keyEl) && keyEl.ValueKind == JsonValueKind.String ? keyEl.GetString() : null;
        if (r.TryGetProperty("source_dtype", out var sd) && sd.GetString() != "float16") throw Bad($"{where} reads {sd} values; only float16 is supported");
        if (r.TryGetProperty("dtype", out var dd) && dd.GetString() != "float32") throw Bad($"{where} writes {dd} values; only float32 is supported");

        if (!r.TryGetProperty("gather", out var g) || g.ValueKind != JsonValueKind.Object) throw Bad($"{where} has no gather");
        var shape = IntArray(g, "shape", where);
        var strides = LongArray(g, "strides", where);
        long gatherBase = Long(g, "base", where);
        if (shape.Count == 0 || shape.Count > MaxRank || strides.Count != shape.Count)
            throw Bad($"{where} needs a gather of 1 to {MaxRank} axes with one stride per axis");
        if (shape.Any(s => s <= 0) || strides.Any(s => s < 0) || gatherBase < 0)
            throw Bad($"{where} has a gather with an empty axis or a negative stride or base");
        long product = 1;
        foreach (int s in shape) product *= s;
        if (product != count) throw Bad($"{where} gathers {product} values but its count is {count}");
        var gather = new TemplateGather(shape, strides, gatherBase);

        var multipliers = new List<float>();
        if (r.TryGetProperty("ops", out var ops))
        {
            if (ops.ValueKind != JsonValueKind.Array) throw Bad($"{where} has \"ops\" that are not a list");
            foreach (var op in ops.EnumerateArray())
            {
                if (op.ValueKind != JsonValueKind.Array || op.GetArrayLength() != 2 || op[0].GetString() != "mul"
                    || op[1].ValueKind != JsonValueKind.Number)
                    throw Bad($"{where} has an op this app does not know (only [\"mul\", factor])");
                float factor = (float)op[1].GetDouble(); // the reference rounds the double to float32 the same way
                if (!float.IsFinite(factor)) throw Bad($"{where} multiplies by a factor that is not finite");
                multipliers.Add(factor);
            }
        }

        bool plain = gather.IsContiguous && multipliers.Count == 0;
        bool ok = kind switch
        {
            TemplateRegionKind.Identity => plain && gatherBase == 0,
            TemplateRegionKind.Slice or TemplateRegionKind.Inline => plain,
            TemplateRegionKind.Transpose => !gather.IsContiguous && multipliers.Count == 0,
            _ => multipliers.Count > 0,
        };
        if (!ok) throw Bad($"{where} does not have the shape of a {kindText} region");
        return new TemplateRegion(kind, file, offset, count, storage, gather, multipliers, key);
    }

    /// <summary>Regions of one file must not overlap.</summary>
    private static void CheckOverlaps(List<TemplateRegion> regions)
    {
        foreach (var group in regions.GroupBy(r => r.File, StringComparer.Ordinal))
        {
            TemplateRegion? previous = null;
            foreach (var r in group.OrderBy(r => r.Offset))
            {
                if (previous is not null && r.Offset < previous.Offset + previous.Length)
                    throw Bad($"{r.Label} overlaps {previous.Label}");
                previous = r;
            }
        }
    }

    /// <summary>A relative path with <c>/</c> separators, no empty, <c>.</c> or <c>..</c> part, no backslash, colon or control character.</summary>
    public static bool IsSafeRelativePath(string? path) =>
        !string.IsNullOrEmpty(path)
        && path.IndexOfAny(new[] { '\\', ':' }) < 0
        && !path.Any(char.IsControl)
        && path.Split('/').All(part => part.Length > 0 && part != "." && part != "..");

    private static TemplatePin? Pin(JsonElement root, string name, bool sizeRequired)
    {
        if (!root.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.Object) return null;
        string label = $"the {name} entry";
        string file = Str(el, "name", label);
        string sha = Str(el, "sha256", label);
        if (!ModelManifestParser.IsSha256(sha)) throw Bad($"{label} needs a SHA-256 of exactly 64 hex characters");
        long size = 0;
        if (el.TryGetProperty("size", out _)) size = Long(el, "size", label);
        if (size < 0 || (sizeRequired && size == 0)) throw Bad($"{label} needs its size in bytes");
        return new TemplatePin(file, sha.ToLowerInvariant(), size);
    }

    private static InvalidDataException Bad(string why) => new($"The model template mapping is not usable: {why}.");

    private static string Str(JsonElement o, string key, string where) =>
        o.TryGetProperty(key, out var el) && el.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(el.GetString())
            ? el.GetString()!
            : throw Bad($"{where} has no \"{key}\"");

    private static long Long(JsonElement o, string key, string where) =>
        o.TryGetProperty(key, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long v)
            ? v
            : throw Bad($"{where} has no whole number \"{key}\"");

    private static int Int(JsonElement o, string key, string where)
    {
        long v = Long(o, key, where);
        return v is >= int.MinValue and <= int.MaxValue ? (int)v : throw Bad($"{where} has a \"{key}\" that is too large");
    }

    private static List<int> IntArray(JsonElement o, string key, string where) =>
        LongArray(o, key, where).Select(v => v is >= 0 and <= int.MaxValue ? (int)v : throw Bad($"{where} has a \"{key}\" value out of range")).ToList();

    private static List<long> LongArray(JsonElement o, string key, string where)
    {
        if (!o.TryGetProperty(key, out var el) || el.ValueKind != JsonValueKind.Array) throw Bad($"{where} has no \"{key}\" list");
        var list = new List<long>();
        foreach (var v in el.EnumerateArray())
        {
            if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt64(out long x)) throw Bad($"{where} has a \"{key}\" value that is not a whole number");
            list.Add(x);
        }
        return list;
    }
}
