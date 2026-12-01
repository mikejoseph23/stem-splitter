using StemSplitter.Core.Dsp;

namespace StemSplitter.Core.Tests.Dsp;

public class ComplexFftTests
{
    [Theory]
    [InlineData(2)]
    [InlineData(8)]
    [InlineData(64)]
    [InlineData(512)]
    public void Forward_matches_a_direct_dft(int n)
    {
        var (re, im) = Signal(n);
        var (wantRe, wantIm) = Dft(re, im, -1);
        new ComplexFft(n).Forward(re, im);
        for (int k = 0; k < n; k++)
        {
            Assert.Equal(wantRe[k], re[k], 1e-9);
            Assert.Equal(wantIm[k], im[k], 1e-9);
        }
    }

    [Fact]
    public void Inverse_of_forward_is_n_times_the_input()
    {
        const int n = 4096;
        var (re, im) = Signal(n);
        var (r0, i0) = ((double[])re.Clone(), (double[])im.Clone());
        var fft = new ComplexFft(n);
        fft.Forward(re, im);
        fft.Inverse(re, im);
        for (int i = 0; i < n; i++)
        {
            Assert.Equal(r0[i], re[i] / n, 1e-12);
            Assert.Equal(i0[i], im[i] / n, 1e-12);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(12)]
    public void Sizes_that_are_not_a_power_of_two_are_rejected(int n) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ComplexFft(n));

    private static (double[] Re, double[] Im) Signal(int n)
    {
        var re = new double[n];
        var im = new double[n];
        for (int i = 0; i < n; i++)
        {
            re[i] = Math.Sin(0.37 * i) + 0.25 * Math.Cos(1.9 * i + 0.3);
            im[i] = 0.5 * Math.Cos(0.11 * i * i % 7.0);
        }
        return (re, im);
    }

    private static (double[] Re, double[] Im) Dft(double[] re, double[] im, int sign)
    {
        int n = re.Length;
        var outRe = new double[n];
        var outIm = new double[n];
        for (int k = 0; k < n; k++)
            for (int t = 0; t < n; t++)
            {
                double a = sign * 2 * Math.PI * ((long)k * t % n) / n;
                outRe[k] += re[t] * Math.Cos(a) - im[t] * Math.Sin(a);
                outIm[k] += re[t] * Math.Sin(a) + im[t] * Math.Cos(a);
            }
        return (outRe, outIm);
    }
}
