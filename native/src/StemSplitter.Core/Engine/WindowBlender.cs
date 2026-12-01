namespace StemSplitter.Core.Engine;

/// <summary>
/// Blends model windows into the samples <c>[start, end)</c> of a track: accumulate <c>weight * window</c> and
/// <c>weight</c> over the overlap, then divide. Order matters for exact reproduction of Python, so windows are added
/// in ascending offset order, each product is rounded to float32 before it is added, and nothing is fused.
/// Planning (<see cref="WindowGrid"/>) and inference live elsewhere; this class only blends, so a stream can reuse it
/// window by window.
/// </summary>
public sealed class WindowBlender
{
    private readonly int _stems;
    private readonly int _channels;
    private readonly int _segment;
    private readonly float[] _weights;
    private readonly float[] _accumulated;
    private readonly float[] _weightSum;
    private int _windowsAdded;

    /// <summary>Starts a blend for <c>[start, end)</c>.</summary>
    /// <param name="stems">Number of stems S.</param>
    /// <param name="channels">Channels per stem.</param>
    /// <param name="segment">The model window length.</param>
    /// <param name="weights">The triangular weights from <see cref="WindowGrid.Weights"/> (shared, not copied).</param>
    /// <param name="start">First sample of the range.</param>
    /// <param name="end">One past the last sample of the range.</param>
    public WindowBlender(int stems, int channels, int segment, float[] weights, long start, long end)
    {
        if (weights.Length != segment) throw new ArgumentException("Weights must have one entry per window sample.", nameof(weights));
        if (end <= start) throw new ArgumentOutOfRangeException(nameof(end), "The range is empty.");
        _stems = stems;
        _channels = channels;
        _segment = segment;
        _weights = weights;
        Start = start;
        End = end;
        int n = checked((int)(end - start));
        _accumulated = new float[checked(stems * channels * n)];
        _weightSum = new float[n];
    }

    /// <summary>First sample of the range.</summary>
    public long Start { get; }

    /// <summary>One past the last sample of the range.</summary>
    public long End { get; }

    /// <summary>Samples per channel in the range.</summary>
    public int Length => _weightSum.Length;

    /// <summary>
    /// Adds one window's model output. <paramref name="windowStems"/> is the whole model output, planar
    /// <c>[S * channels * segment]</c>; the left trim of a short window is applied here.
    /// </summary>
    public void Add(GridWindow window, ReadOnlySpan<float> windowStems)
    {
        if (windowStems.Length != _stems * _channels * _segment)
            throw new ArgumentException($"Expected {_stems * _channels * _segment} stem samples, got {windowStems.Length}.", nameof(windowStems));
        long a = Math.Max(window.Offset, Start);
        long b = Math.Min(window.Offset + window.Length, End);
        if (a >= b) return;
        int n = Length;
        int count = (int)(b - a);
        int inWindow = (int)(a - window.Offset);        // first weight index
        int dest = (int)(a - Start);                    // first range index
        int source = window.TrimLeft + inWindow;        // first model-output index

        var w = _weights.AsSpan(inWindow, count);
        for (int s = 0; s < _stems; s++)
        {
            for (int c = 0; c < _channels; c++)
            {
                var acc = _accumulated.AsSpan((s * _channels + c) * n + dest, count);
                var src = windowStems.Slice((s * _channels + c) * _segment + source, count);
                for (int i = 0; i < count; i++)
                {
                    float product = w[i] * src[i]; // rounded here, as torch rounds w * win before the add
                    acc[i] += product;
                }
            }
        }
        var sum = _weightSum.AsSpan(dest, count);
        for (int i = 0; i < count; i++) sum[i] += w[i];
        _windowsAdded++;
    }

    /// <summary>
    /// Divides the accumulated windows by the accumulated weights and writes planar <c>[S * channels * n]</c> into
    /// <paramref name="dest"/>. Throws if some sample was never covered by a window.
    /// </summary>
    public void Finish(Span<float> dest)
    {
        int n = Length;
        if (dest.Length != _accumulated.Length)
            throw new ArgumentException($"Expected {_accumulated.Length} output samples, got {dest.Length}.", nameof(dest));
        for (int i = 0; i < n; i++)
            if (!(_weightSum[i] > 0))
                throw new InvalidOperationException($"Sample {Start + i} was not covered by any window ({_windowsAdded} added).");
        for (int row = 0; row < _stems * _channels; row++)
        {
            var acc = _accumulated.AsSpan(row * n, n);
            var outRow = dest.Slice(row * n, n);
            for (int i = 0; i < n; i++) outRow[i] = acc[i] / _weightSum[i];
        }
    }
}
