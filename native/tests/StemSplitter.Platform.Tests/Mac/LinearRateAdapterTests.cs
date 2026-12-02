using StemSplitter.Platform.Mac.Capture;

namespace StemSplitter.Platform.Tests;

public class LinearRateAdapterTests
{
    [Fact]
    public void Halving_the_rate_doubles_the_frames_and_keeps_a_ramp_straight()
    {
        var adapter = new LinearRateAdapter(24000, 48000);
        var input = new float[200];
        for (int i = 0; i < 100; i++) input[i * 2] = input[i * 2 + 1] = i;
        var output = new float[adapter.MaxOutputFrames(100) * 2];
        int written = adapter.Process(input, output);
        Assert.InRange(written / 2, 196, 200);
        // output frame k sits at source position k / 2 (the first source frame only primes the interpolator)
        for (int k = 0; k < written / 2; k++) Assert.Equal(k / 2f, output[k * 2], 0.01f);
    }

    [Fact]
    public void Calls_in_pieces_produce_the_same_audio_as_one_call()
    {
        var input = new float[2 * 400];
        for (int i = 0; i < 400; i++) input[i * 2] = input[i * 2 + 1] = (float)Math.Sin(i * 0.05);

        var whole = new LinearRateAdapter(44100, 48000);
        var a = new float[whole.MaxOutputFrames(400) * 2];
        int na = whole.Process(input, a);

        var parts = new LinearRateAdapter(44100, 48000);
        var b = new List<float>();
        for (int at = 0; at < 400; at += 37)
        {
            int n = Math.Min(37, 400 - at);
            var piece = new float[parts.MaxOutputFrames(n) * 2];
            int got = parts.Process(input.AsSpan(at * 2, n * 2), piece);
            b.AddRange(piece.Take(got));
        }
        Assert.Equal(na, b.Count);
        for (int i = 0; i < na; i++) Assert.Equal(a[i], b[i], 1e-5f);
    }
}
