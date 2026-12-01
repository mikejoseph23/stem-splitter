using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace StemSplitter.Core.Dsp;

/// <summary>
/// An in-place radix-2 complex FFT of one fixed power-of-two size, in double precision, unscaled in both directions.
/// Managed and portable: no native dependency. Instances are immutable after construction and safe to share between
/// threads; each call works only on the arrays it is given.
/// </summary>
public sealed class ComplexFft
{
    private readonly int _n;
    private readonly int[] _swapA;
    private readonly int[] _swapB;
    // Twiddles in stage order: entry [half + k] is exp(-2 pi i k / (2 half)) for the stage whose butterflies span half.
    private readonly double[] _twRe;
    private readonly double[] _twIm;

    /// <summary>Builds the tables for <paramref name="size"/> points (a power of two, at least 2).</summary>
    public ComplexFft(int size)
    {
        if (size < 2 || (size & (size - 1)) != 0) throw new ArgumentOutOfRangeException(nameof(size), size, "The FFT size must be a power of two, at least 2.");
        _n = size;

        int bits = System.Numerics.BitOperations.Log2((uint)size);
        var a = new List<int>();
        var b = new List<int>();
        for (int i = 0; i < size; i++)
        {
            int r = 0;
            for (int bit = 0; bit < bits; bit++) r |= ((i >> bit) & 1) << (bits - 1 - bit);
            if (r > i) { a.Add(i); b.Add(r); }
        }
        _swapA = a.ToArray();
        _swapB = b.ToArray();

        // The same expression the engine spike used (cos and sin of 2 pi (k * step) / N), so the numbers match it.
        _twRe = new double[size];
        _twIm = new double[size];
        for (int half = 1; half < size; half <<= 1)
        {
            int step = size / (2 * half);
            for (int k = 0; k < half; k++)
            {
                double angle = 2 * Math.PI * (k * step) / size;
                _twRe[half + k] = Math.Cos(angle);
                _twIm[half + k] = Math.Sin(angle);
            }
        }
    }

    /// <summary>Number of points.</summary>
    public int Size => _n;

    /// <summary>Forward transform, <c>X[k] = sum x[n] exp(-2 pi i k n / N)</c>, in place.</summary>
    public void Forward(Span<double> re, Span<double> im) => Transform(re, im, -1.0);

    /// <summary>Inverse transform without the <c>1 / N</c> factor, <c>x[n] = sum X[k] exp(2 pi i k n / N)</c>, in place.</summary>
    public void Inverse(Span<double> re, Span<double> im) => Transform(re, im, 1.0);

    private void Transform(Span<double> reSpan, Span<double> imSpan, double sign)
    {
        if (reSpan.Length < _n || imSpan.Length < _n) throw new ArgumentException($"Both arrays need at least {_n} values.");
        ref double re = ref MemoryMarshal.GetReference(reSpan);
        ref double im = ref MemoryMarshal.GetReference(imSpan);

        for (int s = 0; s < _swapA.Length; s++)
        {
            int i = _swapA[s], j = _swapB[s];
            (Unsafe.Add(ref re, i), Unsafe.Add(ref re, j)) = (Unsafe.Add(ref re, j), Unsafe.Add(ref re, i));
            (Unsafe.Add(ref im, i), Unsafe.Add(ref im, j)) = (Unsafe.Add(ref im, j), Unsafe.Add(ref im, i));
        }

        ref double twRe = ref MemoryMarshal.GetArrayDataReference(_twRe);
        ref double twIm = ref MemoryMarshal.GetArrayDataReference(_twIm);

        // First stage (half = 1): the twiddle is 1.
        for (int a = 0; a < _n; a += 2)
        {
            double ar = Unsafe.Add(ref re, a), ai = Unsafe.Add(ref im, a);
            double br = Unsafe.Add(ref re, a + 1), bi = Unsafe.Add(ref im, a + 1);
            Unsafe.Add(ref re, a) = ar + br; Unsafe.Add(ref im, a) = ai + bi;
            Unsafe.Add(ref re, a + 1) = ar - br; Unsafe.Add(ref im, a + 1) = ai - bi;
        }

        for (int half = 2; half < _n; half <<= 1)
        {
            int span = half << 1;
            for (int start = 0; start < _n; start += span)
            {
                for (int k = 0; k < half; k++)
                {
                    double wr = Unsafe.Add(ref twRe, half + k);
                    double wi = sign * Unsafe.Add(ref twIm, half + k);
                    int a = start + k, b = a + half;
                    double xr = Unsafe.Add(ref re, b), xi = Unsafe.Add(ref im, b);
                    double tr = xr * wr - xi * wi, ti = xr * wi + xi * wr;
                    double ar = Unsafe.Add(ref re, a), ai = Unsafe.Add(ref im, a);
                    Unsafe.Add(ref re, b) = ar - tr; Unsafe.Add(ref im, b) = ai - ti;
                    Unsafe.Add(ref re, a) = ar + tr; Unsafe.Add(ref im, a) = ai + ti;
                }
            }
        }
    }
}
