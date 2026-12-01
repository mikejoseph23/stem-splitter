using System.Text.Json;
using StemSplitter.Core.Engine;

namespace StemSplitter.Core.Tests;

/// <summary>The window grid: golden plans from Python (checked there against Demucs' own <c>TensorChunk</c>) and the rules by hand.</summary>
public class WindowGridTests
{
    [Fact]
    public void Every_golden_plan_matches()
    {
        using var doc = GoldenFiles.Json("engine", "grid.json");
        int chunksChecked = 0;
        foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            int seg = c.GetProperty("segment").GetInt32();
            long n = c.GetProperty("num_samples").GetInt64();
            int chunkSamples = c.GetProperty("chunk_samples").GetInt32();
            Assert.Equal(c.GetProperty("stride").GetInt32(), WindowGrid.Stride(seg));
            var plan = new ChunkPlan(n, chunkSamples);
            var chunks = c.GetProperty("chunks").EnumerateArray().ToList();
            Assert.Equal(plan.NumChunks, chunks.Count);

            foreach (var chunk in chunks)
            {
                int index = chunk.GetProperty("index").GetInt32();
                var (start, end) = plan.Bounds(index);
                string label = $"seg {seg} n {n} chunk {index}";
                Assert.True(chunk.GetProperty("start").GetInt64() == start && chunk.GetProperty("end").GetInt64() == end, label);
                Assert.True(chunk.GetProperty("first_window").GetInt64() == WindowGrid.FirstWindowIndex(start, seg), label + " first window");

                var expected = chunk.GetProperty("windows").EnumerateArray().ToList();
                var actual = WindowGrid.WindowsForRange(n, start, end, seg);
                Assert.True(expected.Count == actual.Count, $"{label}: {actual.Count} windows, expected {expected.Count}");
                for (int i = 0; i < expected.Count; i++)
                {
                    var e = expected[i];
                    var w = actual[i];
                    Assert.True(
                        e.GetProperty("offset").GetInt64() == w.Offset && e.GetProperty("length").GetInt32() == w.Length
                        && e.GetProperty("input_start").GetInt64() == w.InputStart && e.GetProperty("trim_left").GetInt32() == w.TrimLeft,
                        $"{label} window {i}: {w}");
                    AssertInput(n, seg, w, e.GetProperty("pad_left").GetInt32(), e.GetProperty("pad_right").GetInt32(), label);
                }
                chunksChecked++;
            }
        }
        Assert.True(chunksChecked > 100);
    }

    // Feeds a marker track (sample j holds j + 1 on channel 0 and -(j + 1) on channel 1) and checks the window input:
    // zeros for the padding, the markers of the real samples in between.
    private static void AssertInput(long n, int seg, GridWindow w, int padLeft, int padRight, string label)
    {
        var mix = new float[2 * n];
        for (long j = 0; j < n; j++) { mix[j] = j + 1; mix[n + j] = -(j + 1); }
        var input = new float[2 * seg];
        WindowGrid.FillInput(mix, n, 2, w, seg, input);
        for (int c = 0; c < 2; c++)
        {
            float sign = c == 0 ? 1 : -1;
            for (int i = 0; i < seg; i++)
            {
                float expected = i < padLeft || i >= seg - padRight ? 0 : sign * (w.InputStart + i + 1);
                if (input[c * seg + i] != expected)
                    Assert.Fail($"{label}: channel {c} sample {i} of window at {w.Offset} is {input[c * seg + i]}, expected {expected}");
            }
        }
    }

    [Fact]
    public void Stride_is_three_quarters_of_a_segment()
    {
        Assert.Equal(257985, WindowGrid.Stride(343980));
        Assert.Equal(750, WindowGrid.Stride(1000));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(999, 0)]
    [InlineData(1000, 1)]   // floor(0 / 750) + 1
    [InlineData(1749, 1)]
    [InlineData(1750, 2)]   // floor(750 / 750) + 1
    [InlineData(5000, 6)]   // floor(4000 / 750) + 1 = 5 + 1
    public void First_window_index_floors(long start, long expected) =>
        Assert.Equal(expected, WindowGrid.FirstWindowIndex(start, 1000));

    [Fact]
    public void Floor_division_is_not_truncation()
    {
        // (start - segment) is negative near the start of a track. C# would truncate -1 / 750 to 0, Python floors to -1.
        Assert.Equal(-1, WindowGrid.FloorDiv(-1, 750));
        Assert.Equal(-1, WindowGrid.FloorDiv(-750, 750));
        Assert.Equal(-2, WindowGrid.FloorDiv(-751, 750));
        Assert.Equal(0, WindowGrid.FloorDiv(749, 750));
        Assert.Equal(1, WindowGrid.FloorDiv(750, 750));
    }

    [Fact]
    public void A_track_shorter_than_one_window_is_centered_in_it()
    {
        var w = WindowGrid.WindowAt(700, 0, 1000);
        Assert.Equal(new GridWindow(0, 700, -150, 150), w);
    }

    [Fact]
    public void The_short_final_window_is_centered_on_its_samples()
    {
        // Track of 2500: windows at 0, 750, 1500, 2250. The last has 250 real samples: delta 750, input from 2250 - 375.
        var windows = WindowGrid.WindowsForRange(2500, 0, 2500, 1000);
        Assert.Equal(new long[] { 0, 750, 1500, 2250 }, windows.Select(x => x.Offset));
        Assert.Equal(new GridWindow(2250, 250, 1875, 375), windows[^1]);
    }

    [Fact]
    public void A_chunk_runs_only_the_windows_that_touch_it()
    {
        // Chunk [4000, 5000): windows at 3750 (reaches 4750) and 4500; 3000 ends at 4000 and 5250 starts after.
        var windows = WindowGrid.WindowsForRange(10000, 4000, 5000, 1000);
        Assert.Equal(new long[] { 3750, 4500 }, windows.Select(x => x.Offset));
    }

    [Fact]
    public void Weights_are_triangular_with_the_peak_at_one()
    {
        var w = WindowGrid.Weights(343980);
        Assert.Equal(343980, w.Length);
        Assert.Equal(1f / 171990f, w[0]);
        Assert.Equal(1f, w[171989]);
        Assert.Equal(1f, w[171990]);
        Assert.Equal(1f / 171990f, w[^1]);
        Assert.Equal(2f / 171990f, w[1]);
        Assert.Equal(2f / 171990f, w[^2]);
    }

    [Fact]
    public void Odd_segments_peak_at_the_larger_half()
    {
        var w = WindowGrid.Weights(5); // arange(1, 3) then arange(3, 0, -1) = 1 2 3 2 1, divided by 3
        Assert.Equal(new[] { 1f / 3, 2f / 3, 1f, 2f / 3, 1f / 3 }, w);
    }
}
