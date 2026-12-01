using StemSplitter.Platform.Audio;

namespace StemSplitter.Platform.Tests.Audio;

/// <summary>
/// The windowed-sinc resampler the shim plugs into miniaudio for every device whose rate is not 44.1 kHz (48 kHz on
/// the Mac Studio's speakers). miniaudio's stock linear one measured 1.5 dB down at 10 kHz with images 20 dB down, which
/// is why it was replaced; these tests keep the replacement honest.
/// </summary>
public class ResamplerTests
{
    private static float[] Sine(double hz, int rate, double seconds)
    {
        var x = new float[(int)(rate * seconds)];
        for (int i = 0; i < x.Length; i++) x[i] = (float)Math.Sin(2 * Math.PI * hz * i / rate);
        return x;
    }

    private static float[] Resample(int rateIn, int rateOut, float[] input, int block)
    {
        var output = new float[(int)((long)input.Length * rateOut / rateIn) + 64];
        int n = StemAudioNative.sa_test_resample(rateIn, rateOut, input, input.Length, output, output.Length, block);
        Assert.True(n > 0, $"resampler returned {n}");
        return output.AsSpan(0, n).ToArray();
    }

    /// <summary>Fits the ideal sine at <paramref name="hz"/> and returns its gain and everything else, both in dB.</summary>
    private static (double GainDb, double ResidualDb) Fit(float[] y, double hz, int rate)
    {
        int a0 = rate / 4, a1 = y.Length - rate / 4;
        double ss = 0, cc = 0, sc = 0, ys = 0, yc = 0;
        for (int i = a0; i < a1; i++)
        {
            double t = 2 * Math.PI * hz * i / rate, s = Math.Sin(t), c = Math.Cos(t);
            ss += s * s; cc += c * c; sc += s * c; ys += y[i] * s; yc += y[i] * c;
        }
        double det = ss * cc - sc * sc, a = (ys * cc - yc * sc) / det, b = (yc * ss - ys * sc) / det;
        double sig = 0, res = 0;
        for (int i = a0; i < a1; i++)
        {
            double t = 2 * Math.PI * hz * i / rate, fit = a * Math.Sin(t) + b * Math.Cos(t), r = y[i] - fit;
            sig += fit * fit; res += r * r;
        }
        return (20 * Math.Log10(Math.Sqrt(a * a + b * b)), 10 * Math.Log10(res / sig));
    }

    [Theory]
    [InlineData(44100, 48000, 1000)]
    [InlineData(44100, 48000, 10000)]
    [InlineData(44100, 48000, 18000)]
    [InlineData(44100, 96000, 15000)]
    [InlineData(48000, 44100, 1000)]     // an input device at 48 kHz, into the 44.1 kHz monitor and input tap
    [InlineData(48000, 44100, 15000)]
    [InlineData(96000, 44100, 10000)]
    public void Tones_pass_flat_with_everything_else_85_dB_down(int rateIn, int rateOut, double hz)
    {
        var y = Resample(rateIn, rateOut, Sine(hz, rateIn, 1.5), 441);
        var (gain, residual) = Fit(y, hz, rateOut);
        Assert.InRange(gain, -0.01, 0.01);
        Assert.True(residual < -85, $"{rateIn} -> {rateOut} at {hz} Hz: residual {residual:F1} dB");
    }

    [Fact]
    public void Output_length_follows_the_rate_ratio_minus_the_filter_delay()
    {
        var y = Resample(44100, 48000, new float[44100], 512);
        // 32 input frames of delay are still inside the filter at the end.
        Assert.InRange(y.Length, 48000 - 36, 48000 - 33);
    }

    [Fact]
    public void Block_size_does_not_change_the_output()
    {
        var x = Sine(3000, 44100, 0.5);
        var a = Resample(44100, 48000, x, 1);
        var b = Resample(44100, 48000, x, 441);
        var c = Resample(44100, 48000, x, 4096);
        Assert.Equal(a, b);
        Assert.Equal(a, c);
    }

    [Fact]
    public void Images_of_audible_content_are_removed()
    {
        // 19.5 kHz at 44.1 kHz has its first image at 24.6 kHz; at 96 kHz output nothing may be left of it. (Content
        // between 20 and 22 kHz images into 22 to 24 kHz, inside the filter's transition band, where it is only partly
        // removed; it is inaudible there, and at 48 kHz output it stays above 22 kHz.)
        var y = Resample(44100, 96000, Sine(19500, 44100, 1.0), 441);
        var (_, residual) = Fit(y, 19500, 96000);
        Assert.True(residual < -80, $"residual {residual:F1} dB");
    }
}
