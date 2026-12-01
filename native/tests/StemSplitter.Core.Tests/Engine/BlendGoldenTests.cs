using System.Text.Json;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;

namespace StemSplitter.Core.Tests;

/// <summary>
/// The whole grid, normalization and blend against what Python's real <c>DemucsSeparator</c> grid code produced over
/// the positional fake model (see <c>PositionalFakeModel</c>), whole and in several chunk sizes.
/// </summary>
public class BlendGoldenTests
{
    [Fact]
    public void Every_golden_blend_matches_python_whole_and_chunked()
    {
        using var doc = GoldenFiles.Json("engine", "blend.json");
        int cases = 0;
        foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            string name = c.GetProperty("name").GetString()!;
            int seg = c.GetProperty("segment").GetInt32();
            int n = c.GetProperty("num_samples").GetInt32();
            int stems = c.GetProperty("sources").GetInt32();
            var wav = new AudioBuffer(GoldenFiles.Floats("engine", c.GetProperty("input").GetString()!), 2, n);
            var expected = GoldenFiles.Floats("engine", c.GetProperty("stems").GetString()!);

            var separator = new GridSeparator(new PositionalFakeModel(seg, stems));
            var track = separator.Prepare(wav);
            Assert.Equal(c.GetProperty("mean").GetDouble(), track.Mean, 12);
            Assert.Equal(c.GetProperty("std").GetDouble(), track.Std, 12);

            var chunkSizes = c.GetProperty("chunk_sizes").EnumerateArray().Select(e => e.GetInt32()).Append(n);
            foreach (int chunkSamples in chunkSizes)
            {
                var plan = new ChunkPlan(n, chunkSamples);
                for (int index = 0; index < plan.NumChunks; index++)
                {
                    var (start, end) = plan.Bounds(index);
                    int len = (int)(end - start);
                    var dest = new float[stems * 2 * len];
                    separator.SeparateChunk(track, plan, index, dest);
                    for (int row = 0; row < stems * 2; row++)
                        NormalizationTests.AssertClose(
                            expected.AsSpan(row * n + (int)start, len), dest.AsSpan(row * len, len),
                            $"{name} chunk {chunkSamples} #{index} row {row}");
                }
            }
            cases++;
        }
        Assert.True(cases >= 5);
    }
}
