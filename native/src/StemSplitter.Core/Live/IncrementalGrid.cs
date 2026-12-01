using StemSplitter.Core.Engine;

namespace StemSplitter.Core.Live;

/// <summary>Receives a run of final separated samples from an <see cref="IncrementalGrid"/>.</summary>
/// <param name="start">Stream index of the first sample.</param>
/// <param name="length">Samples per channel in the run.</param>
/// <param name="stems">Planar float32 <c>[S][2][length]</c>, valid only during the call.</param>
public delegate void GridOutput(long start, int length, ReadOnlySpan<float> stems);

/// <summary>
/// The window grid as a stream. Stereo samples go in; a window runs as soon as its whole segment (343,980 samples for
/// the real model) has arrived; a sample comes out once the last window covering it has run. <see cref="Complete"/>
/// runs the remaining windows with the short-window rule, so a finite stream gives exactly what
/// <see cref="GridSeparator"/> gives for the same samples, bit for bit, when that is fed with mean 0 and standard
/// deviation 1.
/// </summary>
/// <remarks>
/// <para><b>Normalization.</b> A stream has no whole track to measure, so samples reach the model as they are (mean 0,
/// standard deviation 1). The model normalizes each window internally; the live-against-file comparison in the tests
/// measures what this costs.</para>
/// <para><b>When samples come out.</b> Window <c>k</c> sits at <c>k * stride</c> (stride 257,985) and is the last to
/// cover <c>[k * stride, (k + 1) * stride)</c>, so that block is emitted as soon as window <c>k</c> has run. The first
/// sample of a block therefore waits a whole segment (7.8 s) for its window, the last waits <c>segment − stride</c>
/// (1.95 s); the live delay is built on the worst case.</para>
/// <para><b>Arithmetic.</b> The blend is <see cref="WindowBlender"/>'s, sample for sample: windows in ascending order,
/// each product rounded to float32 before it is added to an accumulator that starts at zero, then one division. Only the
/// overlap of the previous window is kept between blocks.</para>
/// <para>Not thread-safe. The live session's worker thread owns it; the model runs inline in <see cref="Push"/>.</para>
/// </remarks>
public sealed class IncrementalGrid
{
    private const int Channels = 2;

    private readonly IWindowModel _model;
    private readonly GridOutput _output;
    private readonly int _segment;
    private readonly int _stride;
    private readonly int _overlap;
    private readonly int _stems;
    private readonly float[] _weights;

    // Input, planar per channel: _input[c][i] is stream sample _inputStart + i.
    private readonly float[][] _input;
    private long _inputStart;
    private int _inputLength;

    private readonly float[] _modelIn;
    private readonly float[] _modelOut;
    private readonly float[] _block;

    // The previous window's share of [nextOffset, nextOffset + overlap): accumulated w * x per row, and w.
    private readonly float[] _carry;
    private readonly float[] _carryWeight;
    private bool _hasCarry;

    private long _nextWindow;      // index of the next window to run
    private bool _completed;

    /// <summary>Builds a grid over <paramref name="model"/>; final samples go to <paramref name="output"/>.</summary>
    public IncrementalGrid(IWindowModel model, GridOutput output)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(output);
        if (model.Descriptor.Channels != Channels) throw new ArgumentException("The live grid handles stereo models only.", nameof(model));
        _model = model;
        _output = output;
        _segment = model.Descriptor.SegmentSamples;
        _stride = WindowGrid.Stride(_segment);
        _overlap = _segment - _stride;
        _stems = model.Descriptor.Sources.Count;
        _weights = WindowGrid.Weights(_segment);

        int capacity = 2 * _segment + _stride;
        _input = new float[Channels][];
        for (int c = 0; c < Channels; c++) _input[c] = new float[capacity];
        _modelIn = new float[Channels * _segment];
        _modelOut = new float[_stems * Channels * _segment];
        _block = new float[_stems * Channels * _stride];
        _carry = new float[_stems * Channels * _overlap];
        _carryWeight = new float[_overlap];
    }

    /// <summary>The model's window length.</summary>
    public int Segment => _segment;

    /// <summary>Distance between windows.</summary>
    public int Stride => _stride;

    /// <summary>Stems per sample.</summary>
    public int StemCount => _stems;

    /// <summary>Samples pushed so far.</summary>
    public long Pushed { get; private set; }

    /// <summary>Samples emitted (final) so far; everything below this index has been handed to the output.</summary>
    public long Emitted { get; private set; }

    /// <summary>Windows run so far.</summary>
    public long WindowsRun { get; private set; }

    /// <summary>True after <see cref="Complete"/>.</summary>
    public bool IsComplete => _completed;

    /// <summary>
    /// Appends interleaved stereo frames and runs every window whose segment is now complete, emitting the samples they
    /// finalize. The model runs on the caller's thread.
    /// </summary>
    public void Push(ReadOnlySpan<float> interleavedStereo)
    {
        if (_completed) throw new InvalidOperationException("The stream was completed.");
        if (interleavedStereo.Length % Channels != 0) throw new ArgumentException("Expected whole stereo frames.", nameof(interleavedStereo));
        int frames = interleavedStereo.Length / Channels;
        int at = 0;
        while (at < frames)
        {
            // Never hold more than the next window needs, so the buffer stays fixed.
            long windowEnd = _nextWindow * _stride + _segment;
            int room = (int)Math.Min(frames - at, Math.Max(1, windowEnd - Pushed));
            Append(interleavedStereo.Slice(at * Channels, room * Channels));
            at += room;
            while (Pushed >= _nextWindow * _stride + _segment) RunFullWindow();
        }
    }

    /// <summary>
    /// Ends the stream: runs the windows that start before the last sample (short ones fed centered, as the file path
    /// does) and emits every remaining sample. Nothing is emitted for an empty stream.
    /// </summary>
    public void Complete()
    {
        if (_completed) return;
        _completed = true;
        long n = Pushed;
        long regionStart = _nextWindow * _stride;
        if (n <= regionStart) return;
        int length = checked((int)(n - regionStart));
        int rows = _stems * Channels;
        var acc = new float[rows * length];
        var weight = new float[length];

        if (_hasCarry)
        {
            int m = Math.Min(_overlap, length);
            for (int r = 0; r < rows; r++) Array.Copy(_carry, r * _overlap, acc, r * length, m);
            Array.Copy(_carryWeight, weight, m);
        }

        for (long k = _nextWindow; k * _stride < n; k++)
        {
            var window = WindowGrid.WindowAt(n, k * _stride, _segment);
            FillInput(window.InputStart, n);
            RunModel();
            int from = (int)(window.Offset - regionStart);
            for (int r = 0; r < rows; r++)
            {
                var row = acc.AsSpan(r * length + from, window.Length);
                var src = _modelOut.AsSpan(r * _segment + window.TrimLeft, window.Length);
                for (int i = 0; i < window.Length; i++)
                {
                    float product = _weights[i] * src[i];
                    row[i] += product;
                }
            }
            var ws = weight.AsSpan(from, window.Length);
            for (int i = 0; i < window.Length; i++) ws[i] += _weights[i];
        }

        for (int r = 0; r < rows; r++)
        {
            var row = acc.AsSpan(r * length, length);
            for (int i = 0; i < length; i++) row[i] /= weight[i];
        }
        _output(regionStart, length, acc);
        Emitted = n;
        _hasCarry = false;
    }

    private void Append(ReadOnlySpan<float> interleaved)
    {
        int frames = interleaved.Length / Channels;
        Compact();
        int at = _inputLength;
        if (at + frames > _input[0].Length) throw new InvalidOperationException("The live grid's input buffer overflowed.");
        var left = _input[0];
        var right = _input[1];
        for (int f = 0; f < frames; f++)
        {
            left[at + f] = interleaved[f * 2];
            right[at + f] = interleaved[f * 2 + 1];
        }
        _inputLength += frames;
        Pushed += frames;
    }

    /// <summary>Drops input no pending window can need: everything before the next window's offset less half a segment.</summary>
    private void Compact()
    {
        long keepFrom = Math.Max(0, _nextWindow * _stride - _segment / 2);
        int drop = (int)Math.Clamp(keepFrom - _inputStart, 0, _inputLength);
        if (drop == 0) return;
        for (int c = 0; c < Channels; c++) Array.Copy(_input[c], drop, _input[c], 0, _inputLength - drop);
        _inputStart += drop;
        _inputLength -= drop;
    }

    /// <summary>Copies the model input for a window from <paramref name="inputStart"/>: real samples where the stream has them (below <paramref name="end"/>), zeros elsewhere.</summary>
    private void FillInput(long inputStart, long end)
    {
        long from = Math.Max(Math.Max(0, inputStart), _inputStart);
        long to = Math.Min(end, inputStart + _segment);
        for (int c = 0; c < Channels; c++)
        {
            var dst = _modelIn.AsSpan(c * _segment, _segment);
            dst.Clear();
            if (to > from)
                _input[c].AsSpan((int)(from - _inputStart), (int)(to - from)).CopyTo(dst[(int)(from - inputStart)..]);
        }
    }

    private void RunModel()
    {
        _model.Infer(_modelIn, _modelOut);
        WindowsRun++;
    }

    /// <summary>Runs window <c>_nextWindow</c> (whole segment available) and emits <c>[k * stride, (k + 1) * stride)</c>.</summary>
    private void RunFullWindow()
    {
        long offset = _nextWindow * _stride;
        FillInput(offset, offset + _segment);
        RunModel();

        int rows = _stems * Channels;
        for (int r = 0; r < rows; r++)
        {
            var src = _modelOut.AsSpan(r * _segment, _segment);
            var dst = _block.AsSpan(r * _stride, _stride);
            int i = 0;
            if (_hasCarry)
            {
                var carry = _carry.AsSpan(r * _overlap, _overlap);
                for (; i < _overlap; i++)
                {
                    float a = carry[i];
                    float product = _weights[i] * src[i];
                    a += product;
                    float w = _carryWeight[i];
                    w += _weights[i];
                    dst[i] = a / w;
                }
            }
            for (; i < _stride; i++)
            {
                float a = 0f;
                float product = _weights[i] * src[i];
                a += product;
                float w = 0f;
                w += _weights[i];
                dst[i] = a / w;
            }
            // This window's share of the next block's overlap.
            var nextCarry = _carry.AsSpan(r * _overlap, _overlap);
            for (int j = 0; j < _overlap; j++)
            {
                float a = 0f;
                float product = _weights[_stride + j] * src[_stride + j];
                a += product;
                nextCarry[j] = a;
            }
        }
        for (int j = 0; j < _overlap; j++)
        {
            float w = 0f;
            w += _weights[_stride + j];
            _carryWeight[j] = w;
        }
        _hasCarry = true;
        _nextWindow++;
        _output(offset, _stride, _block);
        Emitted = offset + _stride;
    }
}
