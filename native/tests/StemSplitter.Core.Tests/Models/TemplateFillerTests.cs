#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using StemSplitter.Core.Models;

namespace StemSplitter.Core.Tests.Models;

/// <summary>
/// The filler against <c>native/golden/model-template/</c>: a tiny synthetic template, mapping and checkpoint (no Meta
/// data) covering every region kind, filled by the Python reference (<c>scripts/make_golden_template.py</c>).
/// </summary>
public class TemplateFillerTests : IDisposable
{
    private const string Golden = "model-template";
    private readonly string _root = Directory.CreateTempSubdirectory("stem-fill").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    internal static string GoldenPath(string file) => Path.Combine(GoldenFiles.Dir(Golden), file);

    internal static byte[] GoldenMappingBytes() => File.ReadAllBytes(GoldenPath("mapping.json"));

    private string Out() => Directory.CreateDirectory(Path.Combine(_root, Guid.NewGuid().ToString("N"))).FullName;

    private static Task<TemplateFillResult> Fill(string template, byte[] mapping, string checkpoint, string output) =>
        TemplateFiller.FillAsync(template, TemplateMapping.Parse(mapping), checkpoint, output);

    [Fact]
    public async Task The_golden_template_fills_to_the_reference_bytes_and_tree_hash()
    {
        using var expected = GoldenFiles.Json(Golden, "expected.json");
        var result = await Fill(GoldenPath("template.zip"), GoldenMappingBytes(), GoldenPath("checkpoint.th"), Out());

        string package = result.PackageDirectory;
        foreach (var file in expected.RootElement.GetProperty("files").EnumerateObject())
        {
            string rel = file.Name.Replace('/', Path.DirectorySeparatorChar);
            byte[] want = File.ReadAllBytes(Path.Combine(GoldenFiles.Dir(Golden), "expected", "tiny.package", rel));
            Assert.Equal(want, File.ReadAllBytes(Path.Combine(package, rel)));
            Assert.Equal(file.Value.GetString(), Convert.ToHexStringLower(SHA256.HashData(want)));
        }
        Assert.Equal(expected.RootElement.GetProperty("tree_sha256").GetString(), await TreeHash.ComputeAsync(package));

        var kinds = expected.RootElement.GetProperty("kinds");
        Assert.Equal(kinds.GetProperty("identity").GetInt32(), result.Kinds[TemplateRegionKind.Identity]);
        Assert.Equal(kinds.GetProperty("slice").GetInt32(), result.Kinds[TemplateRegionKind.Slice]);
        Assert.Equal(kinds.GetProperty("fold").GetInt32(), result.Kinds[TemplateRegionKind.Fold]);
        Assert.Equal(kinds.GetProperty("inline").GetInt32(), result.Kinds[TemplateRegionKind.Inline]);
        Assert.Equal(kinds.GetProperty("transpose").GetInt32(), result.Kinds[TemplateRegionKind.Transpose]);
        Assert.Equal(7, result.Regions);
    }

    [Fact]
    public async Task A_transpose_region_writes_the_source_tensor_transposed()
    {
        // The ONNX export's MatMul weights: W [3, 4] stored as its [4, 3] transpose, and rows 1 and 2 of a [4, 4] tensor
        // stored as [4, 2]. Written out by hand from the checkpoint's float16 values, in the flat net.weights file.
        var result = await Fill(GoldenPath("template.zip"), GoldenMappingBytes(), GoldenPath("checkpoint.th"), Out());
        byte[] file = File.ReadAllBytes(Path.Combine(result.PackageDirectory, "net.weights"));
        using var zip = ZipFile.OpenRead(GoldenPath("checkpoint.th"));
        float[] w = Halves(zip, "archive/data/5"), inProj = Halves(zip, "archive/data/1");
        float At(int index) => BitConverter.ToSingle(file, 4 * index);

        Assert.Equal(new[] { 1.5f, -2f, 3.25f }, new[] { At(0), At(1), At(2) }); // constants left alone
        for (int i = 0; i < 4; i++)
            for (int j = 0; j < 3; j++)
                Assert.Equal(BitConverter.SingleToInt32Bits(w[j * 4 + i]), BitConverter.SingleToInt32Bits(At(3 + i * 3 + j)));
        Assert.Equal(new[] { 0.75f, 8f }, new[] { At(15), At(16) });
        for (int i = 0; i < 4; i++)
            for (int j = 0; j < 2; j++)
                Assert.Equal(BitConverter.SingleToInt32Bits(inProj[(1 + j) * 4 + i]), BitConverter.SingleToInt32Bits(At(17 + i * 2 + j)));
        Assert.Equal(25 * 4, file.Length);
    }

    [Fact]
    public async Task Each_kind_writes_the_values_the_rules_say()
    {
        // Independent of the golden bytes: read the checkpoint's float16 values and apply the documented rules by hand.
        var result = await Fill(GoldenPath("template.zip"), GoldenMappingBytes(), GoldenPath("checkpoint.th"), Out());
        var mapping = TemplateMapping.Parse(GoldenMappingBytes());
        using var zip = ZipFile.OpenRead(GoldenPath("checkpoint.th"));
        foreach (var r in mapping.Regions)
        {
            float[] src = Halves(zip, r.Storage);
            byte[] file = File.ReadAllBytes(Path.Combine(result.PackageDirectory, r.File.Replace('/', Path.DirectorySeparatorChar)));
            for (int n = 0; n < r.Count; n++)
            {
                // Destination index n in row-major order of the gather's shape, back to its source index.
                long s = r.Gather.Base, rest = n;
                for (int a = r.Gather.Shape.Count - 1; a >= 0; a--)
                {
                    s += rest % r.Gather.Shape[a] * r.Gather.Strides[a];
                    rest /= r.Gather.Shape[a];
                }
                float want = src[s];
                foreach (float m in r.Multipliers) want *= m;
                float got = BitConverter.ToSingle(file, (int)r.Offset + 4 * n);
                Assert.Equal(BitConverter.SingleToInt32Bits(want), BitConverter.SingleToInt32Bits(got));
            }
        }
    }

    private static float[] Halves(ZipArchive zip, string entry)
    {
        using var s = zip.GetEntry(entry)!.Open();
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        byte[] raw = ms.ToArray();
        return Enumerable.Range(0, raw.Length / 2).Select(i => (float)BitConverter.ToHalf(raw, 2 * i)).ToArray();
    }

    // ------------------------------------------------------------ inputs that do not belong together

    [Fact]
    public async Task A_checkpoint_with_another_hash_is_refused_before_anything_is_written()
    {
        string other = Path.Combine(_root, "other.th");
        byte[] bytes = File.ReadAllBytes(GoldenPath("checkpoint.th"));
        bytes[^1] ^= 1;
        File.WriteAllBytes(other, bytes);
        string output = Out();

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => Fill(GoldenPath("template.zip"), GoldenMappingBytes(), other, output));
        Assert.Contains("checkpoint", ex.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
    }

    [Fact]
    public async Task A_template_with_another_hash_is_refused()
    {
        string other = Path.Combine(_root, "t.zip");
        File.Copy(GoldenPath("template.zip"), other);
        File.AppendAllText(other, " ");
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => Fill(other, GoldenMappingBytes(), GoldenPath("checkpoint.th"), Out()));
        Assert.Contains("model template", ex.Message);
    }

    [Fact]
    public async Task A_region_that_is_not_zero_in_the_template_stops_the_fill()
    {
        // A different template (unpinned in the mapping) whose weight.bin holds data where a region should be zero.
        string template = RewriteTemplate("Data/com.apple.CoreML/weights/weight.bin", b => { b[b.Length - 65] = 7; return b; } /* inside the last (fold) region */, out byte[] mapping);
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => Fill(template, mapping, GoldenPath("checkpoint.th"), Out()));
        Assert.Contains("not zero in the template", ex.Message);
    }

    [Fact]
    public async Task A_transpose_region_that_is_not_zero_in_the_template_stops_the_fill()
    {
        string template = RewriteTemplate("net.weights", b => { b[^1] = 1; return b; } /* the last value of the part-transpose */, out byte[] mapping);
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => Fill(template, mapping, GoldenPath("checkpoint.th"), Out()));
        Assert.Contains("not zero in the template", ex.Message);
    }

    [Fact]
    public async Task A_template_without_a_mapped_file_is_refused()
    {
        string template = RewriteTemplate("Data/com.apple.CoreML/model.mlmodel", null, out byte[] mapping);
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => Fill(template, mapping, GoldenPath("checkpoint.th"), Out()));
        Assert.Contains("has no file Data/com.apple.CoreML/model.mlmodel", ex.Message);
    }

    [Fact]
    public async Task A_region_past_the_end_of_its_file_is_refused()
    {
        byte[] mapping = EditMapping(m => m["regions"]![4]!["offset"] = 100);
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => Fill(GoldenPath("template.zip"), mapping, GoldenPath("checkpoint.th"), Out()));
        Assert.Contains("past the end", ex.Message);
    }

    [Fact]
    public async Task A_gather_past_the_end_of_its_tensor_is_refused()
    {
        byte[] mapping = EditMapping(m => m["regions"]![2]!["gather"]!["base"] = 11);
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => Fill(GoldenPath("template.zip"), mapping, GoldenPath("checkpoint.th"), Out()));
        Assert.Contains("which has 16", ex.Message);
    }

    [Fact]
    public async Task An_identity_region_must_cover_its_whole_tensor()
    {
        byte[] mapping = EditMapping(m =>
        {
            m["regions"]![0]!["storage"] = "archive/data/1"; // 16 values, the region takes 6
        });
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => Fill(GoldenPath("template.zip"), mapping, GoldenPath("checkpoint.th"), Out()));
        Assert.Contains("whole tensor", ex.Message);
    }

    [Fact]
    public async Task A_storage_the_checkpoint_lacks_is_refused()
    {
        byte[] mapping = EditMapping(m => m["regions"]![3]!["storage"] = "archive/data/99");
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => Fill(GoldenPath("template.zip"), mapping, GoldenPath("checkpoint.th"), Out()));
        Assert.Contains("archive/data/99", ex.Message);
    }

    [Fact]
    public async Task A_template_entry_outside_the_package_folder_is_refused()
    {
        string template = Path.Combine(_root, "escape.zip");
        File.Copy(GoldenPath("template.zip"), template);
        using (var zip = ZipFile.Open(template, ZipArchiveMode.Update))
        {
            using var s = zip.CreateEntry("tiny.package/../evil.txt").Open();
            s.Write("x"u8);
        }
        byte[] mapping = EditMapping(m => m.Remove("template"));
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => Fill(template, mapping, GoldenPath("checkpoint.th"), Out()));
        Assert.Contains("evil.txt", ex.Message);
    }

    [Fact]
    public async Task The_output_package_must_not_exist_yet()
    {
        string output = Out();
        Directory.CreateDirectory(Path.Combine(output, "tiny.package"));
        await Assert.ThrowsAsync<IOException>(() => Fill(GoldenPath("template.zip"), GoldenMappingBytes(), GoldenPath("checkpoint.th"), output));
    }

    /// <summary>The golden template with one entry changed (or removed when <paramref name="change"/> is null); the mapping loses its template pin.</summary>
    private string RewriteTemplate(string entryName, Func<byte[], byte[]>? change, out byte[] mapping)
    {
        string path = Path.Combine(_root, $"template-{Guid.NewGuid():N}.zip");
        using (var src = ZipFile.OpenRead(GoldenPath("template.zip")))
        using (var dst = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            foreach (var e in src.Entries)
            {
                using var ms = new MemoryStream();
                using (var s = e.Open()) s.CopyTo(ms);
                byte[] data = ms.ToArray();
                if (e.FullName == "tiny.package/" + entryName)
                {
                    if (change is null) continue;
                    data = change(data);
                }
                using var o = dst.CreateEntry(e.FullName).Open();
                o.Write(data);
            }
        }
        mapping = EditMapping(m => m.Remove("template"));
        return path;
    }

    internal static byte[] EditMapping(Action<JsonObject> edit)
    {
        var node = JsonNode.Parse(GoldenMappingBytes())!.AsObject();
        edit(node);
        return JsonSerializer.SerializeToUtf8Bytes(node);
    }
}
