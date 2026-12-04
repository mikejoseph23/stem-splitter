using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;

namespace StemSplitter.Core.Models;

/// <summary>What a fill did.</summary>
/// <param name="PackageDirectory">The filled package.</param>
/// <param name="Regions">Regions written.</param>
/// <param name="Kinds">Regions written per kind.</param>
/// <param name="Bytes">Bytes written in all (every file of the package).</param>
/// <param name="Elapsed">Wall time, hashing the inputs included.</param>
public sealed record TemplateFillResult(string PackageDirectory, int Regions, IReadOnlyDictionary<TemplateRegionKind, int> Kinds, long Bytes, TimeSpan Elapsed);

/// <summary>
/// Builds a model from a weightless template, its <see cref="TemplateMapping"/> and a checkpoint ("option 3",
/// <c>docs/model-template-spike.md</c>). The checkpoint is a <c>torch.save</c> zip, read as a zip only: the mapping names each
/// tensor by its storage entry, which the checkpoint's SHA-256 pins, so nothing is unpickled. BCL only.
/// </summary>
/// <remarks>
/// The fill streams: each template entry is copied from the zip to its file, and a region's bytes are computed and
/// written in place of the template's zeros as the copy reaches them. Memory stays at the largest single source tensor
/// plus a buffer, never the 200 MB model. The template's bytes in every region must be zero, so a template that does not
/// belong to the mapping stops the fill instead of giving a wrong model. The algorithm is <c>scripts/fill_template.py</c>'s,
/// checked against the golden files in <c>native/golden/model-template/</c>.
/// </remarks>
public static class TemplateFiller
{
    private const int BufferBytes = 1 << 20;

    /// <summary>
    /// Fills <paramref name="templateZip"/> into <c>&lt;<paramref name="outputDirectory"/>&gt;/&lt;package&gt;</c>, which must not
    /// exist yet. Checks the checkpoint's size and SHA-256 (and the template's, when the mapping names it) first.
    /// Throws <see cref="InvalidDataException"/> with a readable message when an input does not match.
    /// </summary>
    /// <param name="templateZip">The template: a zip holding the package as one top-level folder named like it.</param>
    /// <param name="mapping">The template's mapping.</param>
    /// <param name="checkpoint">The checkpoint (a <c>torch.save</c> zip) the mapping was made for.</param>
    /// <param name="outputDirectory">The folder the package is written into.</param>
    /// <param name="progress">Bytes of the package written so far.</param>
    /// <param name="ct">Stops the fill; the partly written package is left for the caller to delete.</param>
    public static async Task<TemplateFillResult> FillAsync(
        string templateZip, TemplateMapping mapping, string checkpoint, string outputDirectory,
        IProgress<long>? progress = null, CancellationToken ct = default)
    {
        var clock = Stopwatch.StartNew();
        await CheckPinAsync(checkpoint, mapping.Checkpoint, "checkpoint", ct).ConfigureAwait(false);
        if (mapping.Template is { } pin) await CheckPinAsync(templateZip, pin, "model template", ct).ConfigureAwait(false);

        string root = Path.GetFullPath(outputDirectory);
        string package = Path.Combine(root, mapping.Package);
        if (Directory.Exists(package) || File.Exists(package)) throw new IOException($"{package} already exists.");

        using var template = OpenZip(templateZip, "model template");
        using var source = OpenZip(checkpoint, "checkpoint");
        var plan = Plan(template, mapping, package);

        var kinds = Enum.GetValues<TemplateRegionKind>().ToDictionary(k => k, _ => 0);
        var tensors = new TensorCache(source);
        var buffer = new byte[BufferBytes];
        long written = 0;
        Directory.CreateDirectory(package);
        foreach (var (entry, destination, regions) in plan)
        {
            ct.ThrowIfCancellationRequested();
            if (destination is null) continue; // a directory entry
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await using var input = entry.Open();
            await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferBytes, useAsync: true);
            long position = 0;
            foreach (var region in regions)
            {
                await CopyAsync(input, output, region.Offset - position, buffer, ct).ConfigureAwait(false);
                await WriteRegionAsync(input, output, region, tensors.Get(region), buffer, ct).ConfigureAwait(false);
                position = region.Offset + region.Length;
                kinds[region.Kind]++;
                progress?.Report(written + position);
            }
            await CopyAsync(input, output, entry.Length - position, buffer, ct).ConfigureAwait(false);
            if (input.ReadByte() >= 0) throw new InvalidDataException($"The model template entry {entry.FullName} is longer than its header says.");
            written += entry.Length;
            progress?.Report(written);
        }
        return new TemplateFillResult(package, plan.Sum(p => p.Regions.Count), kinds, written, clock.Elapsed);
    }

    /// <summary>Every template entry with its destination and its regions in offset order, checked before a byte is written.</summary>
    private static List<(ZipArchiveEntry Entry, string? Destination, List<TemplateRegion> Regions)> Plan(ZipArchive template, TemplateMapping mapping, string package)
    {
        var byFile = mapping.Regions.GroupBy(r => r.File, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderBy(r => r.Offset).ToList(), StringComparer.Ordinal);
        var plan = new List<(ZipArchiveEntry, string?, List<TemplateRegion>)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string prefix = mapping.Package + "/";
        foreach (var e in template.Entries)
        {
            string name = e.FullName.Replace('\\', '/');
            bool isDirectory = name.EndsWith('/');
            string relative = name.StartsWith(prefix, StringComparison.Ordinal) ? name[prefix.Length..].TrimEnd('/') : "";
            if (relative.Length == 0 && isDirectory && name == prefix) { plan.Add((e, null, new())); continue; }
            if (!TemplateMapping.IsSafeRelativePath(relative))
                throw new InvalidDataException($"The model template holds \"{e.FullName}\", which is not inside {prefix}.");
            string destination = Path.GetFullPath(Path.Combine(package, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!destination.StartsWith(package + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidDataException($"The model template holds \"{e.FullName}\", which would be written outside the model folder.");
            if (isDirectory) { plan.Add((e, null, new())); continue; }
            if (!seen.Add(relative)) throw new InvalidDataException($"The model template holds \"{e.FullName}\" twice.");

            var regions = byFile.TryGetValue(relative, out var list) ? list : new List<TemplateRegion>();
            foreach (var r in regions)
                if (r.Offset + r.Length > e.Length)
                    throw new InvalidDataException($"The model template does not match its mapping: {r.Label} ends past the end of the file ({e.Length} bytes).");
            plan.Add((e, destination, regions));
        }
        foreach (string file in byFile.Keys)
            if (!seen.Contains(file)) throw new InvalidDataException($"The model template does not match its mapping: it has no file {file}.");
        return plan;
    }

    /// <summary>Reads the region's template bytes (which must be zero) and writes the region's values instead.</summary>
    private static async Task WriteRegionAsync(Stream input, Stream output, TemplateRegion region, float[] src, byte[] buffer, CancellationToken ct)
    {
        var g = region.Gather;
        if (g.MaxIndex >= src.Length)
            throw new InvalidDataException($"The mapping does not match the checkpoint: {region.Label} reads value {g.MaxIndex} of {region.Storage}, which has {src.Length}.");
        if (region.Kind == TemplateRegionKind.Identity && region.Count != src.Length)
            throw new InvalidDataException($"The mapping does not match the checkpoint: {region.Label} is a whole tensor of {region.Count} values, but {region.Storage} has {src.Length}.");

        int rank = g.Shape.Count;
        var shape = g.Shape;
        var strides = g.Strides;
        var multipliers = region.Multipliers;
        var index = new int[rank];
        long s = g.Base;
        int valuesPerChunk = buffer.Length / 4;
        int done = 0;
        while (done < region.Count)
        {
            int n = Math.Min(valuesPerChunk, region.Count - done);
            var chunk = buffer.AsMemory(0, 4 * n);
            await input.ReadExactlyAsync(chunk, ct).ConfigureAwait(false);
            if (chunk.Span.ContainsAnyExcept((byte)0))
                throw new InvalidDataException($"The model template does not match its mapping: {region.Label} is not zero in the template.");

            var span = chunk.Span;
            for (int i = 0; i < n; i++)
            {
                float v = src[s];
                for (int m = 0; m < multipliers.Count; m++) v *= multipliers[m]; // float32, in the folded order
                BinaryPrimitives.WriteSingleLittleEndian(span.Slice(4 * i, 4), v);
                // Odometer over the destination shape, keeping the source index in step.
                for (int a = rank - 1; a >= 0; a--)
                {
                    s += strides[a];
                    if (++index[a] < shape[a]) break;
                    s -= shape[a] * strides[a];
                    index[a] = 0;
                }
            }
            await output.WriteAsync(chunk, ct).ConfigureAwait(false);
            done += n;
        }
    }

    private static async Task CopyAsync(Stream input, Stream output, long count, byte[] buffer, CancellationToken ct)
    {
        while (count > 0)
        {
            int n = (int)Math.Min(buffer.Length, count);
            await input.ReadExactlyAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
            await output.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
            count -= n;
        }
    }

    private static async Task CheckPinAsync(string path, TemplatePin pin, string what, CancellationToken ct)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new InvalidDataException($"The {what} is not at {path}.");
        if (pin.Size > 0 && info.Length != pin.Size)
            throw new InvalidDataException($"The {what} is {info.Length} bytes, but the mapping was made for {pin.Size} ({pin.Name}).");
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferBytes, useAsync: true);
        string sha = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));
        if (!string.Equals(sha, pin.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"The {what} does not match the SHA-256 its mapping was made for ({pin.Name}).");
    }

    private static ZipArchive OpenZip(string path, string what)
    {
        try { return ZipFile.OpenRead(path); }
        catch (InvalidDataException ex) { throw new InvalidDataException($"The {what} is not a valid zip file ({ex.Message}).", ex); }
    }

    /// <summary>The last source tensor read, widened to float32 (the q and kv halves of one tensor are neighbours).</summary>
    private sealed class TensorCache(ZipArchive zip)
    {
        private string? _name;
        private float[] _values = [];

        public float[] Get(TemplateRegion region)
        {
            if (region.Storage == _name) return _values;
            var entry = zip.GetEntry(region.Storage)
                ?? throw new InvalidDataException($"The checkpoint has no entry {region.Storage}, which {region.Label} reads.");
            if (entry.Length % 2 != 0 || entry.Length > int.MaxValue)
                throw new InvalidDataException($"The checkpoint entry {region.Storage} is not a float16 tensor.");
            var raw = new byte[entry.Length];
            using (var s = entry.Open()) s.ReadExactly(raw);
            var values = new float[raw.Length / 2];
            for (int i = 0; i < values.Length; i++)
                values[i] = (float)BinaryPrimitives.ReadHalfLittleEndian(raw.AsSpan(2 * i, 2)); // exact widening
            (_name, _values) = (region.Storage, values);
            return values;
        }
    }
}
