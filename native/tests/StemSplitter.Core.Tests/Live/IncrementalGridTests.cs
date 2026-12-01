using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Live;

namespace StemSplitter.Core.Tests.Live;

/// <summary>
/// The streaming grid gives exactly what the file path gives (GridSeparator over the whole stream, mean 0 and standard
/// deviation 1), for any stream length and any push size, and releases each block as soon as its last window has run.
/// The positional fake model makes a wrong weight, trim or centered input visible.
/// </summary>
public class IncrementalGridTests
{
    internal static float[] Interleaved(long n, int seed)
    {
        var x = new float[n * 2];
        for (long i = 0; i < n; i++)
        {
            x[i * 2] = (float)(0.4 * Math.Sin(0.013 * i + seed) + 0.1 * Math.Sin(0.31 * i));
            x[i * 2 + 1] = (float)(0.3 * Math.Cos(0.017 * i + seed) - 0.1 * Math.Sin(0.29 * i));
        }
        return x;
    }

    internal static AudioBuffer Planar(float[] interleaved)
    {
        long n = interleaved.Length / 2;
        var b = new AudioBuffer(2, n);
        for (long i = 0; i < n; i++)
        {
            b.Data[(int)i] = interleaved[i * 2];
            b.Data[(int)(n + i)] = interleaved[i * 2 + 1];
        }
        return b;
    }

    /// <summary>The file path with identity normalization: every window GridSeparator would run for the whole stream.</summary>
    internal static float[] FilePath(IWindowModel model, float[] interleaved)
    {
        var wav = Planar(interleaved);
        var sep = new GridSeparator(model);
        var dest = new float[model.Descriptor.Sources.Count * 2 * wav.Length];
        sep.SeparateChunk(new PreparedTrack(wav, 0, 1), new ChunkPlan(wav.Length, checked((int)wav.Length)), 0, dest);
        return dest;
    }

    /// <summary>Collects a grid's output into one planar <c>[S][2][n]</c> array, checking runs arrive in order.</summary>
    internal sealed class Collector(int stems, long n)
    {
        public float[] Stems { get; } = new float[stems * 2 * n];
        public long Next { get; private set; }
        public List<(long Start, int Length, long PushedAt)> Runs { get; } = new();
        public Func<long>? Pushed { get; set; }

        public void Take(long start, int length, ReadOnlySpan<float> planar)
        {
            Assert.Equal(Next, start);
            for (int row = 0; row < stems * 2; row++)
                planar.Slice(row * length, length).CopyTo(Stems.AsSpan((int)(row * n + start), length));
            Runs.Add((start, length, Pushed?.Invoke() ?? -1));
            Next = start + length;
        }
    }

    private static float[] Live(IWindowModel model, float[] interleaved, int block)
    {
        long n = interleaved.Length / 2;
        var collector = new Collector(model.Descriptor.Sources.Count, n);
        var grid = new IncrementalGrid(model, collector.Take);
        for (int at = 0; at < interleaved.Length; at += block * 2)
            grid.Push(interleaved.AsSpan(at, Math.Min(block * 2, interleaved.Length - at)));
        grid.Complete();
        Assert.Equal(n, collector.Next);
        Assert.Equal(n, grid.Emitted);
        return collector.Stems;
    }

    [Theory]
    // segment 400: stride 300, overlap 100
    [InlineData(1)]
    [InlineData(150)]
    [InlineData(399)]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(700)]
    [InlineData(701)]
    [InlineData(1000)]
    [InlineData(1234)]
    [InlineData(3000)]
    [InlineData(3100)]
    public void A_finite_stream_equals_the_file_path_bit_for_bit(int n)
    {
        var model = new PositionalFakeModel(400);
        var x = Interleaved(n, seed: n);
        var expected = FilePath(model, x);
        foreach (int block in new[] { 1, 7, 128, n })
            Assert.Equal(expected, Live(model, x, block));
    }

    [Fact]
    public void Odd_segment_lengths_work_too()
    {
        var model = new PositionalFakeModel(343); // stride 257, overlap 86, centered short windows with odd deltas
        foreach (int n in new[] { 100, 343, 600, 1111 })
        {
            var x = Interleaved(n, seed: 3);
            Assert.Equal(FilePath(model, x), Live(model, x, 50));
        }
    }

    [Fact]
    public void Matches_the_file_path_with_the_real_window_length()
    {
        var model = new PositionalFakeModel(FakeWindowModel.Segment, sources: 2);
        long n = 2 * WindowGrid.Stride(FakeWindowModel.Segment) + FakeWindowModel.Segment / 3; // two full windows and a short tail
        var x = Interleaved(n, seed: 9);
        Assert.Equal(FilePath(model, x), Live(model, x, 4410));
    }

    [Fact]
    public void A_block_is_released_the_moment_its_last_window_has_its_samples()
    {
        var model = new PositionalFakeModel(400);
        var x = Interleaved(2000, seed: 1);
        var collector = new Collector(4, 2000);
        var grid = new IncrementalGrid(model, collector.Take);
        collector.Pushed = () => grid.Pushed;
        for (int i = 0; i < 2000; i++) grid.Push(x.AsSpan(i * 2, 2));

        // Window k (offset 300 k) runs when sample 300 k + 400 arrives and releases [300 k, 300 k + 300).
        Assert.Equal(new long[] { 0, 300, 300, 300, 300, 300 }.Length, collector.Runs.Count);
        for (int k = 0; k < collector.Runs.Count; k++)
        {
            Assert.Equal(300L * k, collector.Runs[k].Start);
            Assert.Equal(300, collector.Runs[k].Length);
            Assert.Equal(300L * k + 400, collector.Runs[k].PushedAt);
        }
        Assert.Equal(6, model.InferCount);
        grid.Complete();
        Assert.Equal(2000, collector.Next);
    }

    [Fact]
    public void An_empty_stream_emits_nothing_and_pushing_after_complete_is_refused()
    {
        var model = new PositionalFakeModel(400);
        var grid = new IncrementalGrid(model, (_, _, _) => Assert.Fail("nothing to emit"));
        grid.Complete();
        Assert.Equal(0, model.InferCount);
        Assert.Throws<InvalidOperationException>(() => grid.Push(new float[2]));
    }
}
