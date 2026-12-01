namespace StemSplitter.Core.Audio;

/// <summary>Mean and standard deviation of a track's mono mix, as the engine normalizes it.</summary>
/// <param name="Mean">Mean of the mono mix, float64.</param>
/// <param name="Std">Unbiased (n − 1) standard deviation of the mono mix; 1 when below 1e-8 or not finite.</param>
public readonly record struct NormalizationStats(double Mean, double Std);

/// <summary>
/// Whole-track normalization, matching <c>normalize</c> in <c>stem_splitter/engine.py</c>: mean and unbiased standard
/// deviation of the mono mix (mean of the channels) in float64, a silent or non-finite track gets <c>std = 1</c>, the
/// model sees <c>(wav − mean) / std</c> and output goes back with <c>out * std + mean</c>, both in float32.
/// </summary>
/// <remarks>
/// The sums use NumPy's pairwise summation (blocks of up to 128 with eight running partial sums), so a track gives
/// the same mean and std here as in Python, bit for bit in practice, without ever holding a float64 copy of the mix.
/// </remarks>
public static class Normalization
{
    /// <summary>A standard deviation below this counts as silence and is replaced by 1.</summary>
    public const double MinStd = 1e-8;

    private const int PairwiseBlock = 128;

    /// <summary>Computes the statistics of <paramref name="wav"/>'s mono mix.</summary>
    public static NormalizationStats Measure(AudioBuffer wav)
    {
        ArgumentNullException.ThrowIfNull(wav);
        long n = wav.Length;
        if (n == 0) throw new ArgumentException("The track is empty.", nameof(wav));
        var data = (ReadOnlySpan<float>)wav.Data;
        int channels = wav.Channels;

        double mean = PairwiseSum(data, channels, n, 0, n, 0, square: false) / n;
        double std = 0;
        if (n > 1)
        {
            double sumSquares = PairwiseSum(data, channels, n, 0, n, mean, square: true);
            std = Math.Sqrt(sumSquares / (n - 1));
        }
        if (!double.IsFinite(std) || std < MinStd) std = 1.0;
        return new NormalizationStats(mean, std);
    }

    /// <summary>Returns <c>(wav − mean) / std</c> as a new buffer, in float32 like the Python code.</summary>
    public static AudioBuffer Normalize(AudioBuffer wav, NormalizationStats stats)
    {
        ArgumentNullException.ThrowIfNull(wav);
        var result = new AudioBuffer(wav.Channels, wav.Length);
        float mean = (float)stats.Mean, std = (float)stats.Std;
        var src = (ReadOnlySpan<float>)wav.Data;
        var dst = result.Data;
        for (int i = 0; i < src.Length; i++) dst[i] = (src[i] - mean) / std;
        return result;
    }

    /// <summary>Maps normalized samples back in place: <c>x * std + mean</c> in float32.</summary>
    public static void Denormalize(Span<float> samples, NormalizationStats stats)
    {
        float mean = (float)stats.Mean, std = (float)stats.Std;
        for (int i = 0; i < samples.Length; i++) samples[i] = samples[i] * std + mean;
    }

    // The mono value at sample j is the sum over channels (in order) divided by the channel count, in float64.
    // With square set, the term is (mono - subtract)^2 instead.
    private static double PairwiseSum(ReadOnlySpan<float> data, int channels, long n, long start, long count, double subtract, bool square)
    {
        if (count <= PairwiseBlock) return LeafSum(data, channels, n, start, (int)count, subtract, square);
        long half = count / 2;
        half -= half % 8; // keep the split on the unroll factor, as NumPy does
        return PairwiseSum(data, channels, n, start, half, subtract, square)
             + PairwiseSum(data, channels, n, start + half, count - half, subtract, square);
    }

    private static double LeafSum(ReadOnlySpan<float> data, int channels, long n, long start, int count, double subtract, bool square)
    {
        Span<double> v = stackalloc double[PairwiseBlock];
        for (int j = 0; j < count; j++)
        {
            double mono = data[(int)(start + j)];
            for (int c = 1; c < channels; c++) mono += data[(int)(c * n + start + j)];
            mono /= channels;
            if (square)
            {
                double d = mono - subtract;
                mono = d * d;
            }
            v[j] = mono;
        }
        return BlockSum(v[..count]);
    }

    private static double BlockSum(ReadOnlySpan<double> a)
    {
        int n = a.Length;
        if (n < 8)
        {
            double sum = 0;
            for (int i = 0; i < n; i++) sum += a[i];
            return sum;
        }
        double r0 = a[0], r1 = a[1], r2 = a[2], r3 = a[3], r4 = a[4], r5 = a[5], r6 = a[6], r7 = a[7];
        int k;
        for (k = 8; k < n - (n % 8); k += 8)
        {
            r0 += a[k]; r1 += a[k + 1]; r2 += a[k + 2]; r3 += a[k + 3];
            r4 += a[k + 4]; r5 += a[k + 5]; r6 += a[k + 6]; r7 += a[k + 7];
        }
        double res = ((r0 + r1) + (r2 + r3)) + ((r4 + r5) + (r6 + r7));
        for (; k < n; k++) res += a[k];
        return res;
    }
}
