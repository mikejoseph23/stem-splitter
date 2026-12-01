using StemSplitter.Core.Audio;
using StemSplitter.Core.Library;

namespace StemSplitter.Core.Tests;

/// <summary>int16 conversion, peaks and the sample layout of <c>stems.i16</c>. Reference values are from <c>cache.py</c> (numpy).</summary>
public class ChunkFormatTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData(0.0f, 0)]
    [InlineData(1.0f, 32767)]
    [InlineData(-1.0f, -32767)]
    [InlineData(1.5f, 32767)]
    [InlineData(-2.0f, -32767)]
    [InlineData(0.1f, 3277)]
    [InlineData(-0.1f, -3277)]
    [InlineData(0.33333334f, 10922)]
    [InlineData(0.5f, 16384)]
    [InlineData(0.25f, 8192)]
    [InlineData(1e-5f, 0)]
    [InlineData(3.0517578e-05f, 1)]
    [InlineData(0.99998f, 32766)]
    [InlineData(0.7071068f, 23170)]
    public void Float_to_int16_matches_numpy(float input, short expected) => Assert.Equal(expected, Int16Pcm.ToInt16(input));

    [Theory]
    [InlineData(4.5777764e-05f, 2)] // x * 32767 is exactly 1.5: ties go to even
    [InlineData(7.6296274e-05f, 2)] // exactly 2.5
    [InlineData(0.00010681478f, 4)] // exactly 3.5
    public void Ties_round_to_even(float input, short expected) => Assert.Equal(expected, Int16Pcm.ToInt16(input));

    [Fact]
    public void Not_a_number_is_silence_and_minus_32768_is_never_produced()
    {
        Assert.Equal(0, Int16Pcm.ToInt16(float.NaN));
        Assert.Equal(-32767, Int16Pcm.ToInt16(float.NegativeInfinity));
        Assert.Equal(32767, Int16Pcm.ToInt16(float.PositiveInfinity));
    }

    [Fact]
    public void Int16_to_float_divides_by_32767()
    {
        Assert.Equal(1.0f, Int16Pcm.ToFloat(32767));
        Assert.Equal(-1.0f, Int16Pcm.ToFloat(-32767));
        Assert.Equal(3.0518509e-05f, Int16Pcm.ToFloat(1));
        Assert.Equal(0.3767510056495666f, Int16Pcm.ToFloat(12345), 7);
    }

    [Fact]
    public void Every_int16_survives_a_round_trip_through_float()
    {
        for (int s = -32767; s <= 32767; s++)
            Assert.Equal((short)s, Int16Pcm.ToInt16(Int16Pcm.ToFloat((short)s)));
    }

    private static AudioBuffer Signal(int n)
    {
        var wav = new AudioBuffer(2, n);
        for (int c = 0; c < 2; c++)
            for (int i = 0; i < n; i++)
                wav.Channel(c)[i] = ((((long)i * 37 + c * 11) % 200) - 100) / 100f;
        return wav;
    }

    [Fact]
    public void Peaks_in_few_buckets_match_numpy()
    {
        var peaks = PeaksCalculator.Compute(Signal(100), buckets: 7);
        Assert.Equal(7, peaks.Buckets);
        Assert.Equal(new[] { -0.945, -0.805, -0.885, -0.815, -0.895, -0.825, -0.905 }, peaks.Min);
        Assert.Equal(new[] { 0.905, 0.825, 0.895, 0.815, 0.885, 0.805, 0.875 }, peaks.Max);
    }

    [Fact]
    public void A_short_track_gets_one_bucket_per_sample()
    {
        var peaks = PeaksCalculator.Compute(Signal(5));
        Assert.Equal(5, peaks.Buckets);
        Assert.Equal(new[] { -0.945, -0.575, -0.205, 0.165, 0.535 }, peaks.Min);
        Assert.Equal(peaks.Min, peaks.Max);
    }

    [Fact]
    public void Peaks_use_two_thousand_buckets_with_numpy_edges()
    {
        var peaks = PeaksCalculator.Compute(Signal(2003));
        Assert.Equal(2000, peaks.Buckets);
        Assert.Equal(new[] { -0.945, -0.575, -0.205, 0.165, 0.535, 0.905 }, peaks.Min.Take(6));
        Assert.Equal(new[] { 0.685, -0.945, -0.575 }, peaks.Min.TakeLast(3));
        Assert.Equal(new[] { 0.685, -0.945, -0.205 }, peaks.Max.TakeLast(3));
    }

    [Fact]
    public void Peaks_round_half_to_even_on_the_exact_value()
    {
        var wav = new AudioBuffer(new[] { 0.03125f, 0.09375f, 0.15625f }, 1, 3);
        Assert.Equal(new[] { 0.0312, 0.0938, 0.1562 }, PeaksCalculator.Compute(wav).Min);
    }

    [Fact]
    public void Peaks_json_round_trips()
    {
        var peaks = PeaksCalculator.Compute(Signal(100), buckets: 7);
        var back = PeaksCalculator.FromJson(PeaksCalculator.ToJson(peaks));
        Assert.Equal(peaks.Buckets, back.Buckets);
        Assert.Equal(peaks.Min, back.Min);
        Assert.Equal(peaks.Max, back.Max);
    }

    [Fact]
    public void A_chunk_is_stored_source_major_at_the_documented_offsets()
    {
        using var library = LibraryKit.Open(_temp.Combine("lib"));
        var source = LibraryKit.WriteSource(_temp.Path, "a.bin", "a");
        library.CreateTrack(LibraryKit.Track("t-1", source, samples: 2500, chunk: 1000));
        var (start, end) = library.ChunkBounds("t-1", 1);
        library.WriteChunk("t-1", 1, LibraryKit.Stems(2, start, (int)(end - start), seed: 3));

        var bytes = File.ReadAllBytes(Path.Combine(_temp.Combine("lib"), "t-1", "stems.i16"));
        Assert.Equal(2 * 2 * 2500 * 2, bytes.Length); // S * channels * N * 2
        for (int s = 0; s < 2; s++)
            for (int c = 0; c < 2; c++)
                foreach (int i in new[] { 1000, 1001, 1999 })
                {
                    long offset = (((long)s * 2 + c) * 2500 + i) * 2;
                    short stored = BitConverter.ToInt16(bytes, (int)offset);
                    Assert.Equal(Int16Pcm.ToInt16(LibraryKit.Value(3, s, c, i)), stored);
                }
        Assert.Equal(0, BitConverter.ToInt16(bytes, (int)(((0L * 2 + 0) * 2500 + 999) * 2))); // chunk 0 untouched
    }

    [Fact]
    public void The_last_chunk_may_be_short()
    {
        using var library = LibraryKit.Open(_temp.Combine("lib"));
        var source = LibraryKit.WriteSource(_temp.Path, "a.bin", "a");
        var info = library.CreateTrack(LibraryKit.Track("t-1", source, samples: 2500, chunk: 1000));
        Assert.Equal(3, info.NumChunks);
        Assert.Equal((2000L, 2500L), library.ChunkBounds("t-1", 2));
        library.WriteChunk("t-1", 2, LibraryKit.Stems(2, 2000, 500, 1));
        Assert.Equal(2 * 2 * 500, library.ReadChunk("t-1", 2).Length);
        Assert.Throws<ArgumentException>(() => library.WriteChunk("t-1", 1, new float[3]));
        Assert.Throws<ArgumentOutOfRangeException>(() => library.ChunkBounds("t-1", 3));
    }

    [Fact]
    public void Samples_come_back_as_the_quantized_input()
    {
        using var library = LibraryKit.Open(_temp.Combine("lib"));
        var source = LibraryKit.WriteSource(_temp.Path, "a.bin", "a");
        library.CreateTrack(LibraryKit.Track("t-1", source));
        var input = LibraryKit.Stems(2, 0, 1000, 5);
        input[0] = 2.0f;   // clamps
        input[1] = -3.0f;
        library.WriteChunk("t-1", 0, input);
        var output = library.ReadChunk("t-1", 0);
        Assert.Equal(1.0f, output[0]);
        Assert.Equal(-1.0f, output[1]);
        for (int i = 2; i < input.Length; i++) Assert.Equal(Int16Pcm.ToFloat(Int16Pcm.ToInt16(input[i])), output[i]);
    }
}
