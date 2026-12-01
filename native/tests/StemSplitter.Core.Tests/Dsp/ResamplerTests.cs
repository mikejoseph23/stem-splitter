using System.Text.Json;
using StemSplitter.Core.Dsp;

namespace StemSplitter.Core.Tests.Dsp;

/// <summary>
/// The streaming resampler against <c>ffmpeg</c>'s on the committed golden signals (a sweep and music-like noise), plus
/// the streaming properties the live pipeline relies on: block size does not matter, equal rates pass through, and a
/// ratio adjustment changes the output count by the expected amount.
/// </summary>
public class ResamplerTests(ITestOutputHelper output)
{
    private const string Dir = "resampler";

    public static TheoryData<string> Cases()
    {
        var data = new TheoryData<string>();
        using var doc = GoldenFiles.Json(Dir, "cases.json");
        foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray()) data.Add(c.GetProperty("name").GetString()!);
        return data;
    }

    private static JsonElement Case(string name)
    {
        using var doc = GoldenFiles.Json(Dir, "cases.json");
        return doc.RootElement.GetProperty("cases").EnumerateArray().First(c => c.GetProperty("name").GetString() == name).Clone();
    }

    /// <summary>Runs a whole signal through a resampler in blocks of <paramref name="block"/> frames.</summary>
    internal static float[] Run(Resampler r, float[] input, int block)
    {
        int ch = r.Channels;
        var output = new List<float>();
        var buffer = new float[8192 * ch];
        for (int at = 0; at < input.Length; at += block * ch)
        {
            int n = Math.Min(block * ch, input.Length - at);
            r.Write(input.AsSpan(at, n));
            int got;
            while ((got = r.Read(buffer)) > 0) output.AddRange(buffer.AsSpan(0, got * ch).ToArray());
        }
        r.Complete();
        int tail;
        while ((tail = r.Read(buffer)) > 0) output.AddRange(buffer.AsSpan(0, tail * ch).ToArray());
        return output.ToArray();
    }

    /// <summary>
    /// SNR of <paramref name="actual"/> against <paramref name="reference"/> below <paramref name="bandHz"/>, per channel
    /// (worst returned): both Hann-windowed over the middle of the signal (the first and last 2 percent are left out),
    /// error and reference energy summed over the FFT bins below the band edge.
    /// </summary>
    internal static double BandSnrDb(float[] reference, float[] actual, int channels, int rate, double bandHz)
    {
        int frames = Math.Min(reference.Length, actual.Length) / channels;
        int skip = frames / 50;
        int n = frames - 2 * skip;
        int size = 1;
        while (size < n) size <<= 1;
        var fft = new ComplexFft(size);
        double worst = double.PositiveInfinity;
        for (int c = 0; c < channels; c++)
        {
            var refRe = new double[size];
            var refIm = new double[size];
            var errRe = new double[size];
            var errIm = new double[size];
            for (int i = 0; i < n; i++)
            {
                double w = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (n - 1));
                double x = reference[(skip + i) * channels + c];
                double y = actual[(skip + i) * channels + c];
                refRe[i] = x * w;
                errRe[i] = (y - x) * w;
            }
            fft.Forward(refRe, refIm);
            fft.Forward(errRe, errIm);
            int top = (int)Math.Floor(bandHz * size / rate);
            double signal = 0, noise = 0;
            for (int k = 1; k <= top; k++)
            {
                signal += refRe[k] * refRe[k] + refIm[k] * refIm[k];
                noise += errRe[k] * errRe[k] + errIm[k] * errIm[k];
            }
            worst = Math.Min(worst, 10 * Math.Log10(signal / Math.Max(noise, 1e-300)));
        }
        return worst;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Matches_ffmpeg_below_the_band_edge(string name)
    {
        var c = Case(name);
        int inRate = c.GetProperty("input_rate").GetInt32();
        int outRate = c.GetProperty("output_rate").GetInt32();
        int channels = c.GetProperty("channels").GetInt32();
        var input = GoldenFiles.Floats(Dir, name + ".in.f32");
        var reference = GoldenFiles.Floats(Dir, name + ".ffmpeg.f32");

        var result = Run(new Resampler(inRate, outRate, channels), input, block: 480);

        Assert.Equal(c.GetProperty("output_frames").GetInt32(), result.Length / channels);
        double snr = BandSnrDb(reference, result, channels, outRate, c.GetProperty("band_hz").GetDouble());
        output.WriteLine($"{name}: {snr:0.0} dB against ffmpeg below {c.GetProperty("band_hz").GetDouble():0} Hz");
        Assert.True(snr >= c.GetProperty("min_snr_db").GetDouble(), $"{name}: {snr:0.0} dB against ffmpeg");
    }

    [Fact]
    public void Block_size_does_not_change_the_output()
    {
        var input = GoldenFiles.Floats(Dir, "48000-44100-noise.in.f32");
        var whole = Run(new Resampler(48000, 44100, 2), input, block: input.Length / 2);
        var small = Run(new Resampler(48000, 44100, 2), input, block: 7);
        Assert.Equal(whole, small);
    }

    [Fact]
    public void Equal_rates_pass_frames_through_untouched_and_without_delay()
    {
        var input = Enumerable.Range(0, 2000).Select(i => (float)Math.Sin(i * 0.37)).ToArray();
        var r = new Resampler(44100, 44100, 2);
        r.Write(input);
        var output = new float[input.Length];
        Assert.Equal(1000, r.Read(output));
        Assert.Equal(input, output);
    }

    [Fact]
    public void A_ratio_adjustment_changes_the_output_count_by_that_ratio_and_keeps_the_signal()
    {
        const int frames = 441000;
        var input = new float[frames];
        for (int i = 0; i < frames; i++) input[i] = (float)(0.5 * Math.Sin(2 * Math.PI * 1000 * i / 44100.0));
        var r = new Resampler(44100, 44100, 1) { RatioAdjust = 1.0005 }; // 500 ppm more output
        var output = Run(r, input, block: 441);
        Assert.InRange(output.Length, frames * 1.0005 - 2, frames * 1.0005 + 2);

        // Still a clean 1 kHz tone (at 1000 / 1.0005 Hz): compare with the ideal over the middle of the output.
        double worstError = 0;
        for (int k = 10000; k < output.Length - 10000; k++)
        {
            double ideal = 0.5 * Math.Sin(2 * Math.PI * 1000 * (k / 1.0005) / 44100.0);
            worstError = Math.Max(worstError, Math.Abs(output[k] - ideal));
        }
        Assert.True(worstError < 1e-4, $"worst error {worstError}");
    }

    [Fact]
    public void Output_frame_zero_sits_on_input_frame_zero()
    {
        // An impulse at input frame 2400 of 48 kHz lands on output frame 2205 of 44.1 kHz, as ffmpeg puts it.
        var input = new float[4800];
        input[2400] = 1;
        var output = Run(new Resampler(48000, 44100, 1), input, block: 100);
        Assert.Equal(4410, output.Length);
        int peak = Array.IndexOf(output, output.Max());
        Assert.Equal(2205, peak);
        Assert.Equal(output[2204], output[2206], 6);
    }
}
