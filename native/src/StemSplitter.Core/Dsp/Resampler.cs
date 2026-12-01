namespace StemSplitter.Core.Dsp;

/// <summary>
/// A streaming windowed-sinc sample-rate converter in managed code (no native dependency), for interleaved float32
/// audio with any channel count. The live pipeline uses it to bring a capture device's rate to the model's 44.1 kHz, and
/// to nudge the ratio by a few parts per million when the capture and output clocks drift apart.
/// </summary>
/// <remarks>
/// <para><b>Filter.</b> A Kaiser-windowed sinc, 64 zero crossings of the lower rate on each side, with the -6 dB point
/// at 95 percent of the lower Nyquist frequency and about 100 dB of stopband. At 44.1 kHz the passband is flat to about
/// 19.8 kHz and the stopband starts at 22.05 kHz. The kernel is tabulated at 1024 points per zero crossing and read with
/// linear interpolation, so any ratio works, including one that changes while the stream runs.</para>
/// <para><b>Timing.</b> Zero phase: output frame k is the signal at input time <c>k * inputRate / outputRate</c>,
/// with input before the first frame taken as silence, as <c>ffmpeg</c>'s resampler does. A finished stream
/// (<see cref="Complete"/>) gives one output frame for every output instant below the input's length. Output lags input
/// by the filter's half width (64 frames at the lower rate) while the stream runs.</para>
/// <para><b>Equal rates.</b> When the rates match and the ratio was never adjusted, frames pass through untouched.</para>
/// <para>Not thread-safe: one writer and reader at a time (the live pipeline's pump thread).</para>
/// </remarks>
public sealed class Resampler
{
    /// <summary>Zero crossings of the lower rate on each side of the kernel.</summary>
    public const int ZeroCrossings = 64;

    /// <summary>-6 dB point as a fraction of the lower rate's Nyquist frequency.</summary>
    public const double Cutoff = 0.95;

    /// <summary>Kaiser window shape (about 100 dB stopband).</summary>
    public const double KaiserBeta = 10.06;

    private const int TablePerCrossing = 1024;

    // One table for every instance: the kernel only depends on the constants above.
    private static readonly double[] Table = BuildTable();

    private readonly int _channels;
    private readonly long _num;              // input frames per output frame = _num / _den (reduced)
    private readonly long _den;
    private readonly double _scale;          // kernel compression for downsampling: min(1, out / in)
    private readonly int _halfTaps;          // input frames each side of the output instant
    private readonly double[] _coefficients;

    // Input history, planar per channel. _history[c][i] is the input frame at absolute index _historyStart + i.
    private float[][] _history;
    private long _historyStart;
    private int _historyLength;

    // The next output instant T, in input frames: _tInt + fraction. The fraction is exact (_fracNum / _den) until the
    // ratio is first adjusted, then a double.
    private long _tInt;
    private long _fracNum;
    private double _frac;
    private bool _exact = true;
    private double _step;                    // input frames per output frame in the adjusted mode
    private double _adjust = 1.0;

    private long _framesIn;
    private long _completeAt = -1;           // input length once Complete was called

    /// <summary>Builds a converter from <paramref name="inputRate"/> to <paramref name="outputRate"/> frames per second.</summary>
    public Resampler(int inputRate, int outputRate, int channels)
    {
        if (inputRate <= 0) throw new ArgumentOutOfRangeException(nameof(inputRate));
        if (outputRate <= 0) throw new ArgumentOutOfRangeException(nameof(outputRate));
        if (channels <= 0) throw new ArgumentOutOfRangeException(nameof(channels));
        InputRate = inputRate;
        OutputRate = outputRate;
        _channels = channels;
        long g = Gcd(inputRate, outputRate);
        _num = inputRate / g;
        _den = outputRate / g;
        _scale = Math.Min(1.0, (double)outputRate / inputRate);
        _halfTaps = (int)Math.Ceiling(ZeroCrossings / _scale) + 1;
        _coefficients = new double[2 * _halfTaps];
        _step = (double)inputRate / outputRate;

        // Silence before the first frame, so output frame 0 sits exactly on input frame 0.
        _history = new float[channels][];
        for (int c = 0; c < channels; c++) _history[c] = new float[Math.Max(4096, 4 * _halfTaps)];
        _historyStart = -_halfTaps;
        _historyLength = _halfTaps;
    }

    /// <summary>Input frames per second.</summary>
    public int InputRate { get; }

    /// <summary>Output frames per second (before <see cref="RatioAdjust"/>).</summary>
    public int OutputRate { get; }

    /// <summary>Channels per frame.</summary>
    public int Channels => _channels;

    /// <summary>Frames written so far.</summary>
    public long FramesIn => _framesIn;

    /// <summary>Frames read so far.</summary>
    public long FramesOut { get; private set; }

    /// <summary>True once <see cref="Complete"/> was called and the tail has been read.</summary>
    public bool Finished => _completeAt >= 0 && !NextOutputExists();

    /// <summary>
    /// Multiplies the conversion ratio (output frames per input frame). 1 is exact; 1.0001 makes 100 parts per million
    /// more output, which is how the live pipeline follows a capture clock that runs slow. Takes effect at the next frame.
    /// </summary>
    public double RatioAdjust
    {
        get => _adjust;
        set
        {
            if (!(value > 0.5 && value < 2.0)) throw new ArgumentOutOfRangeException(nameof(value), "A ratio adjustment is a small correction near 1.");
            if (value == _adjust) return;
            if (_exact)
            {
                _frac = (double)_fracNum / _den;
                _exact = false;
            }
            _adjust = value;
            _step = (double)InputRate / OutputRate / value;
        }
    }

    /// <summary>The most frames one <see cref="Read"/> can return right now (for sizing a buffer).</summary>
    public int PendingFramesUpperBound()
    {
        double inputAhead = _historyStart + _historyLength - (_tInt + 1);
        if (_completeAt >= 0) inputAhead = Math.Max(inputAhead, _completeAt - _tInt);
        return Math.Max(0, (int)Math.Ceiling(Math.Max(0, inputAhead) / StepNow()) + 2);
    }

    /// <summary>Appends interleaved input frames.</summary>
    public void Write(ReadOnlySpan<float> interleaved)
    {
        if (_completeAt >= 0) throw new InvalidOperationException("The stream was completed; no more input is accepted.");
        if (interleaved.Length % _channels != 0) throw new ArgumentException($"Expected whole frames of {_channels} samples.", nameof(interleaved));
        int frames = interleaved.Length / _channels;
        if (frames == 0) return;
        EnsureRoom(frames);
        int at = _historyLength;
        for (int c = 0; c < _channels; c++)
        {
            var h = _history[c];
            for (int f = 0; f < frames; f++) h[at + f] = interleaved[f * _channels + c];
        }
        _historyLength += frames;
        _framesIn += frames;
    }

    /// <summary>
    /// Marks the end of the input. Later reads produce the tail (the input after the last frame is silence), up to the
    /// last output instant below the input's length.
    /// </summary>
    public void Complete()
    {
        if (_completeAt >= 0) return;
        _completeAt = _framesIn;
        // Enough silence for the last instants' kernels.
        EnsureRoom(_halfTaps + 2);
        for (int c = 0; c < _channels; c++) Array.Clear(_history[c], _historyLength, _halfTaps + 2);
        _historyLength += _halfTaps + 2;
    }

    /// <summary>Reads as many output frames as are ready and fit in <paramref name="interleaved"/>. Returns frames read.</summary>
    public int Read(Span<float> interleaved)
    {
        int capacity = interleaved.Length / _channels;
        int produced = 0;
        bool passthrough = InputRate == OutputRate && _exact;
        while (produced < capacity && NextOutputExists())
        {
            int baseIndex = (int)(_tInt - _historyStart);
            if (passthrough)
            {
                for (int c = 0; c < _channels; c++) interleaved[produced * _channels + c] = _history[c][baseIndex];
            }
            else
            {
                double frac = _exact ? (double)_fracNum / _den : _frac;
                int first = baseIndex - _halfTaps + 1;
                int taps = 2 * _halfTaps;
                for (int j = 0; j < taps; j++)
                {
                    // Distance from the output instant to input frame (first + j), in kernel units.
                    double u = Math.Abs((frac + (_halfTaps - 1 - j)) * _scale);
                    _coefficients[j] = Kernel(u) * _scale;
                }
                for (int c = 0; c < _channels; c++)
                {
                    var h = _history[c];
                    double sum = 0;
                    for (int j = 0; j < taps; j++) sum += h[first + j] * _coefficients[j];
                    interleaved[produced * _channels + c] = (float)sum;
                }
            }
            produced++;
            Advance();
        }
        FramesOut += produced;
        Trim();
        return produced;
    }

    private double StepNow() => _exact ? (double)_num / _den : _step;

    private bool NextOutputExists()
    {
        if (_completeAt >= 0)
        {
            double t = _tInt + (_exact ? (double)_fracNum / _den : _frac);
            if (t >= _completeAt) return false;
        }
        bool passthrough = InputRate == OutputRate && _exact;
        long needed = passthrough ? _tInt : _tInt + _halfTaps;
        return needed < _historyStart + _historyLength;
    }

    private void Advance()
    {
        if (_exact)
        {
            _fracNum += _num;
            _tInt += _fracNum / _den;
            _fracNum %= _den;
        }
        else
        {
            _frac += _step;
            double whole = Math.Floor(_frac);
            _tInt += (long)whole;
            _frac -= whole;
        }
    }

    /// <summary>Drops history the next output no longer needs.</summary>
    private void Trim()
    {
        long keepFrom = _tInt - _halfTaps;
        int drop = (int)Math.Clamp(keepFrom - _historyStart, 0, _historyLength);
        if (drop == 0) return;
        _historyStart += drop;
        _historyLength -= drop;
        for (int c = 0; c < _channels; c++) Array.Copy(_history[c], drop, _history[c], 0, _historyLength);
    }

    private void EnsureRoom(int frames)
    {
        int needed = _historyLength + frames;
        if (needed <= _history[0].Length) return;
        int size = Math.Max(needed, _history[0].Length * 2);
        for (int c = 0; c < _channels; c++) Array.Resize(ref _history[c], size);
    }

    private static double Kernel(double u)
    {
        double x = u * TablePerCrossing;
        int i = (int)x;
        if (i >= Table.Length - 1) return 0;
        double f = x - i;
        return Table[i] + (Table[i + 1] - Table[i]) * f;
    }

    private static double[] BuildTable()
    {
        int n = ZeroCrossings * TablePerCrossing;
        var table = new double[n + 2];
        double i0Beta = BesselI0(KaiserBeta);
        for (int i = 0; i <= n; i++)
        {
            double u = (double)i / TablePerCrossing; // in samples of the lower rate
            double x = Cutoff * u;
            double sinc = x == 0 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x);
            double r = u / ZeroCrossings;
            double window = BesselI0(KaiserBeta * Math.Sqrt(Math.Max(0, 1 - r * r))) / i0Beta;
            table[i] = Cutoff * sinc * window;
        }
        table[n + 1] = 0;
        return table;
    }

    private static double BesselI0(double x)
    {
        double sum = 1, term = 1, half = x / 2;
        for (int k = 1; k < 200; k++)
        {
            term *= half / k;
            double t2 = term * term;
            sum += t2;
            if (t2 < sum * 1e-17) break;
        }
        return sum;
    }

    private static long Gcd(long a, long b)
    {
        while (b != 0) (a, b) = (b, a % b);
        return a;
    }
}
