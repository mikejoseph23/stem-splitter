namespace StemSplitter.Core.Engine;

/// <summary>
/// One model window on the track's grid.
/// </summary>
/// <param name="Offset">Where the window sits on the grid (a multiple of the stride), in samples from the start of the track.</param>
/// <param name="Length">Real samples this window covers: the segment, or fewer for the short final window.</param>
/// <param name="InputStart">First sample of the model input, in track coordinates. Negative for a track shorter than one window.</param>
/// <param name="TrimLeft">Samples dropped from the left of the model output to get back to <see cref="Length"/>.</param>
public readonly record struct GridWindow(long Offset, int Length, long InputStart, int TrimLeft);

/// <summary>
/// The window grid as pure functions: which windows touch a sample range, what the model is fed for each, and the
/// blend weights. Nothing here runs a model, so the live pipeline can plan a stream with the same code the file path
/// uses. The rules are the "Window grid" paragraph in the native plan's Contracts; <c>_grid_one</c> in
/// <c>stem_splitter/engine.py</c> (and <c>TensorChunk.padded</c> in Demucs) is normative.
/// </summary>
public static class WindowGrid
{
    /// <summary>Fraction of a window that overlaps its neighbour: windows sit 0.75 of a segment apart.</summary>
    public const double Overlap = 0.25;

    /// <summary>Distance between window offsets: <c>int((1 - overlap) * segment)</c> (257985 for the real model).</summary>
    public static int Stride(int segment)
    {
        if (segment <= 0) throw new ArgumentOutOfRangeException(nameof(segment));
        return (int)((1 - Overlap) * segment);
    }

    /// <summary>
    /// Index of the first window that reaches into a range starting at <paramref name="start"/>:
    /// <c>max(0, floor((start − segment) / stride) + 1)</c>. The division is a floor division; C# integer division
    /// truncates toward zero, which is wrong for the negative numerators near the start of a track.
    /// </summary>
    public static long FirstWindowIndex(long start, int segment)
    {
        long stride = Stride(segment);
        return Math.Max(0, FloorDiv(start - segment, stride) + 1);
    }

    /// <summary>
    /// The windows to run for the samples <c>[start, end)</c> of a track of <paramref name="numSamples"/>, in order:
    /// every window whose offset is below <paramref name="end"/>, starting at <see cref="FirstWindowIndex"/>.
    /// </summary>
    public static IReadOnlyList<GridWindow> WindowsForRange(long numSamples, long start, long end, int segment)
    {
        if (numSamples < 0) throw new ArgumentOutOfRangeException(nameof(numSamples));
        if (start < 0 || end < start || end > numSamples)
            throw new ArgumentOutOfRangeException(nameof(end), $"range [{start}, {end}) is outside a track of {numSamples} samples");
        long stride = Stride(segment);
        var windows = new List<GridWindow>();
        for (long offset = FirstWindowIndex(start, segment) * stride; offset < end; offset += stride)
            windows.Add(WindowAt(numSamples, offset, segment));
        return windows;
    }

    /// <summary>
    /// The window at <paramref name="offset"/>. A full window feeds <c>mix[offset .. offset + segment)</c>. A short
    /// final window (length L below the segment) is fed centered: <c>delta = segment − L</c>, the input starts at
    /// <c>offset − delta / 2</c>, and the output is trimmed by <c>delta / 2</c> on the left.
    /// </summary>
    public static GridWindow WindowAt(long numSamples, long offset, int segment)
    {
        if (offset < 0 || offset >= numSamples) throw new ArgumentOutOfRangeException(nameof(offset));
        int length = (int)Math.Min(segment, numSamples - offset);
        int delta = segment - length;
        return new GridWindow(offset, length, offset - delta / 2, delta / 2);
    }

    /// <summary>
    /// Fills the model input for <paramref name="window"/>: <paramref name="segment"/> samples per channel from
    /// <see cref="GridWindow.InputStart"/>, real audio where the track has it and zeros before the start and after
    /// the end. Both spans are planar, one channel after the other.
    /// </summary>
    /// <param name="mix">The normalized track, planar <c>[channels * numSamples]</c>.</param>
    /// <param name="numSamples">Samples per channel in the track.</param>
    /// <param name="channels">Channel count.</param>
    /// <param name="window">The window to feed.</param>
    /// <param name="segment">The model's window length.</param>
    /// <param name="input">Destination, planar <c>[channels * segment]</c>.</param>
    public static void FillInput(ReadOnlySpan<float> mix, long numSamples, int channels, GridWindow window, int segment, Span<float> input)
    {
        if (input.Length != channels * segment)
            throw new ArgumentException($"Expected {channels * segment} input samples, got {input.Length}.", nameof(input));
        long from = Math.Max(0, window.InputStart);
        long to = Math.Min(numSamples, window.InputStart + segment);
        int padLeft = (int)(from - window.InputStart);
        int real = (int)Math.Max(0, to - from);
        for (int c = 0; c < channels; c++)
        {
            var dst = input.Slice(c * segment, segment);
            dst.Clear();
            if (real > 0) mix.Slice((int)(c * numSamples + from), real).CopyTo(dst[padLeft..]);
        }
    }

    /// <summary>
    /// The triangular blend weights: <c>w[i] = (i + 1) / m</c> for the first half and <c>(segment − i) / m</c> after,
    /// with m the largest value (171990 for the real model), in float32 like torch. A short window uses
    /// <c>w[0 .. L)</c>, not a centered slice.
    /// </summary>
    public static float[] Weights(int segment)
    {
        if (segment <= 0) throw new ArgumentOutOfRangeException(nameof(segment));
        int half = segment / 2;
        float max = segment - half; // the peak: arange(segment - half, 0, -1) starts at segment - half
        var w = new float[segment];
        for (int i = 0; i < half; i++) w[i] = (i + 1) / max;
        for (int i = half; i < segment; i++) w[i] = (segment - i) / max;
        return w;
    }

    /// <summary>Floor division for a positive divisor, correct for negative numerators.</summary>
    public static long FloorDiv(long a, long b)
    {
        long q = a / b;
        return (a % b != 0 && a < 0) ? q - 1 : q;
    }
}
