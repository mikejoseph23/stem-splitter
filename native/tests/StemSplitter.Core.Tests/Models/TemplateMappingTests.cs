using System.Text.Json.Nodes;
using StemSplitter.Core.Models;
using static StemSplitter.Core.Tests.Models.TemplateFillerTests;

namespace StemSplitter.Core.Tests.Models;

/// <summary>The mapping's rules, checked when it is read and before a byte is filled.</summary>
public class TemplateMappingTests
{
    [Fact]
    public void The_golden_mapping_reads_with_every_kind_and_its_pins()
    {
        var m = TemplateMapping.Parse(GoldenMappingBytes());

        Assert.Equal("tiny.package", m.Package);
        Assert.Equal(64, m.Checkpoint.Sha256.Length);
        Assert.NotNull(m.Template);
        Assert.Equal(new[]
            {
                TemplateRegionKind.Identity, TemplateRegionKind.Slice, TemplateRegionKind.Slice, TemplateRegionKind.Fold,
                TemplateRegionKind.Inline, TemplateRegionKind.Transpose, TemplateRegionKind.Transpose,
            },
            m.Regions.Select(r => r.Kind));
        var fold = m.Regions[3];
        Assert.Equal(new[] { 10f, 0.2f, 0.7f }, fold.Multipliers);
        Assert.Equal(5, fold.Gather.MaxIndex); // (2 - 1) * 1 + (3 - 1) * 2: the last of W's 6 values
        var part = m.Regions[6];
        Assert.Empty(part.Multipliers);
        Assert.Equal(11, part.Gather.MaxIndex); // 4 + (4 - 1) * 1 + (2 - 1) * 4: the end of row 2 of the [4, 4] tensor
    }

    [Theory]
    [InlineData("[4, 3]", "[1, 4]", 0, true)]   // a whole [3, 4] tensor, transposed
    [InlineData("[4, 2]", "[1, 4]", 4, true)]   // part of one, transposed
    [InlineData("[1, 4, 3]", "[0, 1, 4]", 0, true)]
    [InlineData("[12]", "[1]", 0, false)]       // one contiguous run is an identity or a slice
    [InlineData("[12]", "[2]", 0, true)]        // every other value: still a strided gather
    public void A_transpose_region_is_any_gather_that_is_not_one_contiguous_run(string shape, string strides, int gatherBase, bool ok)
    {
        int count = JsonNode.Parse(shape)!.AsArray().Aggregate(1, (n, v) => n * v!.GetValue<int>());
        byte[] mapping = EditMapping(m =>
        {
            var r = m["regions"]![5]!;
            r["count"] = count;
            r["gather"] = new JsonObject { ["shape"] = JsonNode.Parse(shape), ["strides"] = JsonNode.Parse(strides), ["base"] = gatherBase };
        });

        if (ok)
        {
            var region = TemplateMapping.Parse(mapping).Regions[5];
            Assert.Equal(TemplateRegionKind.Transpose, region.Kind);
            Assert.Equal(count, region.Count);
        }
        else
        {
            var ex = Assert.Throws<InvalidDataException>(() => TemplateMapping.Parse(mapping));
            Assert.Contains("shape of a transpose region", ex.Message);
        }
    }

    public static TheoryData<string, Action<JsonObject>> Broken => new()
    {
        { "format 2", m => m["format"] = 2 },
        { "no checkpoint", m => m.Remove("checkpoint") },
        { "SHA-256", m => m["checkpoint"]!["sha256"] = "abc" },
        { "needs its size", m => m["checkpoint"]!["size"] = 0 },
        { "package name", m => m["package"] = "../x" },
        { "no regions", m => m["regions"] = new JsonArray() },
        { "does not know", m => m["regions"]![0]!["kind"] = "rotate" },
        { "shape of a transpose region", m => m["regions"]![5]!["ops"] = new JsonArray(new JsonArray("mul", 2.0)) },
        { "shape of a transpose region", m => m["regions"]![0]!["kind"] = "transpose" },
        { "not a plain path", m => m["regions"]![0]!["file"] = "Data/../../etc/passwd" },
        { "not a plain path", m => m["regions"]![0]!["file"] = "/abs/weight.bin" },
        { "not a plain zip entry", m => m["regions"]![0]!["storage"] = "archive\\data\\0" },
        { "gathers 6 values but its count is 7", m => m["regions"]![0]!["count"] = 7 },
        { "negative stride", m => m["regions"]![3]!["gather"]!["strides"] = new JsonArray(0, -1, 2, 0) },
        { "one stride per axis", m => m["regions"]![3]!["gather"]!["strides"] = new JsonArray(0, 1, 2) },
        { "only [\"mul\", factor]", m => m["regions"]![3]!["ops"] = new JsonArray(new JsonArray("add", 1.0)) },
        { "shape of a identity region", m => m["regions"]![0]!["gather"]!["base"] = 1 },
        { "shape of a slice region", m => m["regions"]![1]!["ops"] = new JsonArray(new JsonArray("mul", 2.0)) },
        { "shape of a fold region", m => m["regions"]![3]!["ops"] = new JsonArray() },
        { "only float16", m => m["regions"]![0]!["source_dtype"] = "bfloat16" },
        { "overlaps", m => m["regions"]![2]!["offset"] = m["regions"]![1]!["offset"]!.GetValue<long>() + 4 },
    };

    [Theory]
    [MemberData(nameof(Broken))]
    public void A_broken_mapping_is_refused_with_a_readable_reason(string expected, Action<JsonObject> breakIt)
    {
        var ex = Assert.Throws<InvalidDataException>(() => TemplateMapping.Parse(EditMapping(breakIt)));
        Assert.Contains(expected, ex.Message);
        Assert.StartsWith("The model template mapping is not usable", ex.Message);
    }

    [Theory]
    [InlineData("Data/com.apple.CoreML/weights/weight.bin", true)]
    [InlineData("a", true)]
    [InlineData("", false)]
    [InlineData("a//b", false)]
    [InlineData("./a", false)]
    [InlineData("a/../b", false)]
    [InlineData("a\\b", false)]
    [InlineData("C:/a", false)]
    [InlineData("/a", false)]
    public void Relative_paths_stay_inside_their_root(string path, bool ok) =>
        Assert.Equal(ok, TemplateMapping.IsSafeRelativePath(path));
}
