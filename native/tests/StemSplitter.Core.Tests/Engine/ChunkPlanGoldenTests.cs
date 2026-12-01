using System.Text.Json;
using StemSplitter.Core.Engine;

namespace StemSplitter.Core.Tests;

/// <summary>Every <c>ChunkPlan</c> case in <c>native/golden/engine/chunkplan.json</c>, written by Python's <c>ChunkPlan</c>.</summary>
public class ChunkPlanGoldenTests
{
    [Fact]
    public void Every_golden_case_matches()
    {
        using var doc = GoldenFiles.Json("engine", "chunkplan.json");
        int checkedCases = 0;
        foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            long numSamples = c.GetProperty("num_samples").GetInt64();
            int chunkSamples = c.GetProperty("chunk_samples").GetInt32();
            var plan = new ChunkPlan(numSamples, chunkSamples);
            string label = $"({numSamples}, {chunkSamples})";

            Assert.True(c.GetProperty("num_chunks").GetInt32() == plan.NumChunks, $"num_chunks {label}");
            var bounds = c.GetProperty("bounds").EnumerateArray().ToList();
            Assert.Equal(bounds.Count, plan.NumChunks);
            for (int i = 0; i < bounds.Count; i++)
                Assert.True((bounds[i][0].GetInt64(), bounds[i][1].GetInt64()) == plan.Bounds(i), $"bounds {label} chunk {i}");

            foreach (var probe in c.GetProperty("chunk_at").EnumerateArray())
                Assert.True(probe[1].GetInt32() == plan.ChunkAt(probe[0].GetInt64()), $"chunk_at {label} sample {probe[0]}");
            foreach (var index in c.GetProperty("bounds_out_of_range").EnumerateArray())
                Assert.Throws<ArgumentOutOfRangeException>(() => plan.Bounds(index.GetInt32()));
            foreach (var sample in c.GetProperty("chunk_at_out_of_range").EnumerateArray())
                Assert.Throws<ArgumentOutOfRangeException>(() => plan.ChunkAt(sample.GetInt64()));
            checkedCases++;
        }
        Assert.True(checkedCases >= 10, "the golden file has too few cases");
    }

    [Fact]
    public void Invalid_plans_are_rejected_as_in_python()
    {
        using var doc = GoldenFiles.Json("engine", "chunkplan.json");
        var invalid = doc.RootElement.GetProperty("invalid").EnumerateArray().ToList();
        Assert.NotEmpty(invalid);
        foreach (var c in invalid)
            Assert.Throws<ArgumentOutOfRangeException>(() => new ChunkPlan(c.GetProperty("num_samples").GetInt64(), c.GetProperty("chunk_samples").GetInt32()));
    }
}
