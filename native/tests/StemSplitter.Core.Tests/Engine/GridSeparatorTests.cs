using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;

namespace StemSplitter.Core.Tests;

public class GridSeparatorTests
{
    private const int Seg = 1000;

    private static AudioBuffer Signal(int n, int seed = 1)
    {
        var wav = new AudioBuffer(2, n);
        for (int c = 0; c < 2; c++)
        {
            var ch = wav.Channel(c);
            for (int i = 0; i < n; i++) ch[i] = 0.4f * MathF.Sin((i + seed) * (0.011f + 0.003f * c)) + 0.1f * MathF.Cos(i * 0.31f * seed);
        }
        return wav;
    }

    private static float[] Chunk(GridSeparator s, PreparedTrack t, ChunkPlan plan, int index)
    {
        var (start, end) = plan.Bounds(index);
        var dest = new float[s.Sources.Count * 2 * (int)(end - start)];
        s.SeparateChunk(t, plan, index, dest);
        return dest;
    }

    // Lays chunk results side by side into the whole planar [S, 2, N] result.
    private static float[] Assemble(GridSeparator s, PreparedTrack t, ChunkPlan plan, IEnumerable<int> order)
    {
        int rows = s.Sources.Count * 2;
        var whole = new float[rows * (int)plan.NumSamples];
        foreach (int index in order)
        {
            var (start, end) = plan.Bounds(index);
            int len = (int)(end - start);
            var part = Chunk(s, t, plan, index);
            for (int row = 0; row < rows; row++)
                part.AsSpan(row * len, len).CopyTo(whole.AsSpan(row * (int)plan.NumSamples + (int)start, len));
        }
        return whole;
    }

    [Theory]
    [InlineData(1)]       // far shorter than one window
    [InlineData(700)]
    [InlineData(1000)]
    [InlineData(2500)]    // short final window
    [InlineData(6001)]
    public void Stems_of_the_fake_model_sum_back_to_the_input_less_the_extra_means(int n)
    {
        using var model = new FakeWindowModel(segmentSamples: Seg);
        var separator = new GridSeparator(model);
        var wav = Signal(n);
        var track = separator.Prepare(wav);
        var plan = new ChunkPlan(n, 1500);

        var whole = Assemble(separator, track, plan, Enumerable.Range(0, plan.NumChunks));

        for (int c = 0; c < 2; c++)
            for (int i = 0; i < n; i++)
            {
                float sum = 0;
                for (int s = 0; s < 4; s++) sum += whole[(s * 2 + c) * n + i];
                // Every stem is mapped back with out * std + mean, as in Python, so the mean is added once per stem.
                sum -= 3 * (float)track.Mean;
                Assert.True(Math.Abs(sum - wav.Channel(c)[i]) < 1e-5f, $"channel {c} sample {i}: {sum} vs {wav.Channel(c)[i]}");
            }
    }

    [Fact]
    public void Stems_sum_back_with_the_real_window_length()
    {
        using var model = new FakeWindowModel();
        var separator = new GridSeparator(model);
        int n = 800_000; // two and a bit windows: a short final window at the real size
        var wav = Signal(n);
        var track = separator.Prepare(wav);
        var plan = new ChunkPlan(n, 441_000);

        var whole = Assemble(separator, track, plan, Enumerable.Range(0, plan.NumChunks));

        float worst = 0;
        for (int i = 0; i < n; i += 7)
        {
            float sum = whole[i] + whole[2 * n + i] + whole[4 * n + i] + whole[6 * n + i] - 3 * (float)track.Mean;
            worst = Math.Max(worst, Math.Abs(sum - wav.Channel(0)[i]));
        }
        Assert.True(worst < 1e-5f, $"worst {worst}");
    }

    [Fact]
    public void Chunks_in_any_order_equal_chunks_in_order()
    {
        var separator = new GridSeparator(new PositionalFakeModel(Seg));
        var track = separator.Prepare(Signal(6001, 3));
        var plan = new ChunkPlan(6001, 700);
        int chunks = plan.NumChunks;

        var inOrder = Assemble(separator, track, plan, Enumerable.Range(0, chunks));
        var reversed = Assemble(separator, track, plan, Enumerable.Range(0, chunks).Reverse());
        var shuffled = Assemble(separator, track, plan, Enumerable.Range(0, chunks).OrderBy(i => (i * 7919) % 13));

        Assert.True(inOrder.AsSpan().SequenceEqual(reversed), "reversed order differs");
        Assert.True(inOrder.AsSpan().SequenceEqual(shuffled), "shuffled order differs");
    }

    [Fact]
    public void Running_a_chunk_twice_or_after_others_gives_the_same_bits()
    {
        var separator = new GridSeparator(new PositionalFakeModel(Seg));
        var track = separator.Prepare(Signal(4000));
        var plan = new ChunkPlan(4000, 1000);
        var first = Chunk(separator, track, plan, 2);
        Chunk(separator, track, plan, 0);
        Chunk(separator, track, plan, 3);
        Assert.True(first.AsSpan().SequenceEqual(Chunk(separator, track, plan, 2)));
    }

    [Theory]
    [InlineData(400)]
    [InlineData(1000)]
    [InlineData(1499)]
    [InlineData(2501)]
    public void A_chunked_track_equals_a_whole_file_pass(int chunkSamples)
    {
        var separator = new GridSeparator(new PositionalFakeModel(Seg));
        int n = 6001;
        var track = separator.Prepare(Signal(n, 2));

        var whole = Assemble(separator, track, new ChunkPlan(n, n), new[] { 0 });
        var chunked = Assemble(separator, track, new ChunkPlan(n, chunkSamples), Enumerable.Range(0, new ChunkPlan(n, chunkSamples).NumChunks));

        Assert.True(whole.AsSpan().SequenceEqual(chunked), "chunked and whole results are not identical");
    }

    [Fact]
    public void Chunks_can_run_at_the_same_time()
    {
        var separator = new GridSeparator(new PositionalFakeModel(Seg));
        var track = separator.Prepare(Signal(8000, 5));
        var plan = new ChunkPlan(8000, 900);
        var expected = Enumerable.Range(0, plan.NumChunks).Select(i => Chunk(separator, track, plan, i)).ToArray();

        var actual = new float[plan.NumChunks][];
        Parallel.For(0, plan.NumChunks, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i => actual[i] = Chunk(separator, track, plan, i));

        for (int i = 0; i < expected.Length; i++) Assert.True(expected[i].AsSpan().SequenceEqual(actual[i]), $"chunk {i}");
    }

    [Fact]
    public void A_chunk_runs_only_the_windows_that_touch_it()
    {
        using var model = new FakeWindowModel(segmentSamples: Seg);
        var separator = new GridSeparator(model);
        var track = separator.Prepare(Signal(10000));
        var plan = new ChunkPlan(10000, 1000);

        Chunk(separator, track, plan, 4); // samples 4000 to 5000: windows at 3750 and 4500

        Assert.Equal(2, model.InferCount);
    }

    [Fact]
    public void Sources_and_name_come_from_the_model()
    {
        using var model = new FakeWindowModel(new[] { "a", "b" }, "tiny", Seg);
        var separator = new GridSeparator(model);
        Assert.Equal("tiny", separator.Name);
        Assert.Equal(new[] { "a", "b" }, separator.Sources);
    }

    [Fact]
    public void Mismatched_input_is_rejected()
    {
        var separator = new GridSeparator(new FakeWindowModel(segmentSamples: Seg));
        Assert.Throws<ArgumentException>(() => separator.Prepare(new AudioBuffer(1, 100)));
        Assert.Throws<ArgumentException>(() => separator.Prepare(new AudioBuffer(2, 0)));

        var track = separator.Prepare(Signal(3000));
        var plan = new ChunkPlan(3000, 1000);
        Assert.Throws<ArgumentException>(() => separator.SeparateChunk(track, new ChunkPlan(2999, 1000), 0, new float[4 * 2 * 1000]));
        Assert.Throws<ArgumentException>(() => separator.SeparateChunk(track, plan, 0, new float[10]));
        Assert.Throws<ArgumentOutOfRangeException>(() => separator.SeparateChunk(track, plan, 3, new float[4 * 2 * 1000]));
    }
}
