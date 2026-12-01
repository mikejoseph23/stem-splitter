namespace Harness;

/// <summary>One fixed 7.8 s window in, stems out. Same shape as the plan's IWindowModel.</summary>
public interface IWindowModel : IDisposable
{
    string Name { get; }
    int Sources { get; }
    /// mix planar [2 * Seg], normalized; stems planar [S * 2 * Seg], normalized.
    void Infer(ReadOnlySpan<float> mix, Span<float> stems);
}

/// <summary>
/// Normalization and the window grid from the plan's Engine contract
/// (stem_splitter/engine.py, DemucsSeparator._grid_one), float32 like the Python path.
/// </summary>
public static class Grid
{
    public const int Seg = 343980;
    public const int Stride = (int)(0.75 * Seg); // 257985
    const int Half = Seg / 2;                     // 171990

    static readonly float[] Weight = BuildWeight();

    static float[] BuildWeight()
    {
        var w = new float[Seg];
        for (int i = 0; i < Seg; i++) w[i] = (i < Half ? i + 1 : Seg - i) / (float)Half;
        return w;
    }

    public static (float[] Mix, double Mean, double Std) Normalize(float[] wav, int n)
    {
        double sum = 0;
        for (int i = 0; i < n; i++) sum += ((double)wav[i] + wav[n + i]) / 2;
        double mean = sum / n, ss = 0;
        for (int i = 0; i < n; i++) { double d = ((double)wav[i] + wav[n + i]) / 2 - mean; ss += d * d; }
        double std = n > 1 ? Math.Sqrt(ss / (n - 1)) : 0;
        if (!double.IsFinite(std) || std < 1e-8) std = 1;
        float fm = (float)mean, fs = (float)std;
        var mix = new float[wav.Length];
        for (int i = 0; i < wav.Length; i++) mix[i] = (wav[i] - fm) / fs;
        return (mix, mean, std);
    }

    static long FloorDiv(long a, long b) => a >= 0 ? a / b : -((-a + b - 1) / b);

    /// <summary>
    /// Samples [start, end) of the separated track, normalized, planar [S, 2, end-start].
    /// Returns the number of windows run.
    /// </summary>
    public static int RunChunk(IWindowModel model, float[] mix, int n, int start, int end, float[] dest)
    {
        int S = model.Sources, len = end - start;
        var acc = dest;
        Array.Clear(acc, 0, S * 2 * len);
        var sumW = new float[len];
        var input = new float[2 * Seg];
        var output = new float[S * 2 * Seg];
        long first = Math.Max(0, FloorDiv(start - Seg, Stride) + 1);
        int windows = 0;
        for (long offset = first * Stride; offset < end; offset += Stride)
        {
            int L = (int)Math.Min(Seg, n - offset);
            int delta = Seg - L;
            long from = offset - delta / 2;
            for (int c = 0; c < 2; c++)
                for (int i = 0; i < Seg; i++)
                {
                    long idx = from + i;
                    input[c * Seg + i] = idx >= 0 && idx < n ? mix[c * n + idx] : 0f;
                }
            model.Infer(input, output);
            windows++;
            int trim = delta / 2;
            int a = (int)Math.Max(offset, start), b = (int)Math.Min(offset + L, end);
            if (a >= b) continue;
            for (int i = a; i < b; i++)
            {
                float w = Weight[i - offset];
                sumW[i - start] += w;
            }
            for (int s = 0; s < S; s++)
                for (int c = 0; c < 2; c++)
                {
                    int ob = (s * 2 + c) * Seg + trim - (int)offset;
                    int db = (s * 2 + c) * len - start;
                    for (int i = a; i < b; i++) acc[db + i] += Weight[i - offset] * output[ob + i];
                }
        }
        for (int s = 0; s < S; s++)
            for (int c = 0; c < 2; c++)
            {
                int db = (s * 2 + c) * len;
                for (int i = 0; i < len; i++) acc[db + i] /= sumW[i];
            }
        return windows;
    }

    public static void Denormalize(float[] x, double mean, double std)
    {
        float fm = (float)mean, fs = (float)std;
        for (int i = 0; i < x.Length; i++) x[i] = x[i] * fs + fm;
    }
}
