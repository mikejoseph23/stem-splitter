using StemSplitter.Core.Dsp;

namespace StemSplitter.Core.Tempo;

/// <summary>
/// How the drums are cut into onset frames at a sample rate: the audio is folded to mono and halved in rate (above
/// 32 kHz), then a 23 ms Hann window steps by about 5 ms (200 frames a second). Frame <c>t</c> is centred on decimated
/// sample <c>t * Hop</c>, so on source sample <c>t * Hop * Decimation</c>.
/// </summary>
public sealed class OnsetFraming
{
    /// <summary>The framing for audio at <paramref name="sampleRate"/>.</summary>
    public OnsetFraming(int sampleRate)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        SampleRate = sampleRate;
        Decimation = sampleRate >= 32000 ? 2 : 1;
        double rate = (double)sampleRate / Decimation;
        Hop = Math.Max(1, (int)Math.Round(rate / 200));
        WindowSize = rate >= 16000 ? 512 : 256;
        FrameRate = rate / Hop;
    }

    /// <summary>The source sample rate.</summary>
    public int SampleRate { get; }

    /// <summary>Source samples averaged into one analysis sample (1 or 2).</summary>
    public int Decimation { get; }

    /// <summary>Analysis samples between frames.</summary>
    public int Hop { get; }

    /// <summary>Analysis samples in a frame's window (a power of two).</summary>
    public int WindowSize { get; }

    /// <summary>Frames per second.</summary>
    public double FrameRate { get; }

    /// <summary>Frames for a track of <paramref name="numSamples"/> source samples.</summary>
    public int FrameCount(long numSamples) => (int)(numSamples / Decimation / Hop) + 1;

    /// <summary>The source sample at (fractional) frame <paramref name="frame"/>.</summary>
    public double SampleAt(double frame) => frame * Hop * Decimation;
}

/// <summary>
/// The onset envelope: half-wave rectified spectral flux of the log-compressed magnitude spectrum, one value per frame,
/// the same below <see cref="LowHz"/> only (kick and snare without the hats), and each frame's RMS level. Hits make sharp
/// peaks; held notes and noise make a low, flat line.
/// </summary>
/// <remarks>Not thread-safe: one instance per thread. Allocates only in the constructor.</remarks>
public sealed class OnsetEnvelope
{
    private readonly OnsetFraming _framing;
    private readonly ComplexFft _fft;
    private readonly double[] _window;
    private readonly double[] _re;
    private readonly double[] _im;
    private float[] _prev;
    private float[] _cur;
    private readonly int _lowBins;

    /// <summary>The top of the low band (Hz).</summary>
    public const double LowHz = 2500;

    /// <summary>A calculator for this framing.</summary>
    public OnsetEnvelope(OnsetFraming framing)
    {
        _framing = framing;
        int n = framing.WindowSize;
        _fft = new ComplexFft(n);
        _window = new double[n];
        for (int i = 0; i < n; i++) _window[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n);
        _re = new double[n];
        _im = new double[n];
        _prev = new float[n / 2];
        _cur = new float[n / 2];
        double binHz = framing.SampleRate / (double)framing.Decimation / n;
        _lowBins = Math.Clamp((int)Math.Round(LowHz / binHz), 2, n / 2);
    }

    /// <summary>The framing.</summary>
    public OnsetFraming Framing => _framing;

    /// <summary>
    /// Analysis samples a run of frames <paramref name="from"/> to <paramref name="to"/> (exclusive) reads: from
    /// <c>Start</c>, <c>Length</c> of them (the frame before the first is needed for its flux).
    /// </summary>
    public (long Start, int Length) Span(int from, int to)
    {
        int n = _framing.WindowSize;
        long start = (long)(from - 1) * _framing.Hop - n / 2;
        long end = (long)(to - 1) * _framing.Hop + n / 2;
        return (start, checked((int)(end - start)));
    }

    /// <summary>
    /// Computes frames <paramref name="from"/> to <paramref name="to"/> (exclusive) from <paramref name="samples"/>, the
    /// analysis samples <see cref="Span"/> names (zeros outside the track), into <paramref name="flux"/>,
    /// <paramref name="lowFlux"/> and <paramref name="level"/> at index <c>t - from</c>.
    /// </summary>
    public void Compute(ReadOnlySpan<float> samples, int from, int to, Span<float> flux, Span<float> lowFlux, Span<float> level)
    {
        if (to <= from) return;
        int n = _framing.WindowSize;
        int hop = _framing.Hop;
        if (samples.Length != Span(from, to).Length) throw new ArgumentException("the samples do not cover the frames", nameof(samples));
        Spectrum(samples.Slice(0, n), _prev, out _);
        for (int t = from; t < to; t++)
        {
            int offset = (t - from + 1) * hop;
            Spectrum(samples.Slice(offset, n), _cur, out double rms);
            double sum = 0, low = 0;
            for (int k = 1; k < _cur.Length; k++)
            {
                float d = _cur[k] - _prev[k];
                if (d > 0)
                {
                    sum += d;
                    if (k < _lowBins) low += d;
                }
            }
            flux[t - from] = (float)sum;
            lowFlux[t - from] = (float)low;
            level[t - from] = (float)rms;
            (_prev, _cur) = (_cur, _prev);
        }
    }

    /// <summary>Folds planar stereo (or mono) source samples to mono analysis samples: channels averaged, then decimated.</summary>
    public static void Downmix(ReadOnlySpan<float> left, ReadOnlySpan<float> right, int decimation, Span<float> dest)
    {
        for (int j = 0; j < dest.Length; j++)
        {
            double sum = 0;
            for (int k = 0; k < decimation; k++)
            {
                int i = j * decimation + k;
                sum += left[i] + right[i];
            }
            dest[j] = (float)(sum / (2 * decimation));
        }
    }

    /// <summary>
    /// The whole envelope of mono source audio (tests and offline use): the flux and level of every frame of the track.
    /// </summary>
    public static (float[] Flux, float[] LowFlux, float[] Level, OnsetFraming Framing) Of(ReadOnlySpan<float> mono, int sampleRate)
    {
        var framing = new OnsetFraming(sampleRate);
        var env = new OnsetEnvelope(framing);
        int frames = framing.FrameCount(mono.Length);
        var (start, length) = env.Span(0, frames);
        var buffer = new float[length];
        int d = framing.Decimation;
        for (int i = 0; i < length; i++)
        {
            long j = start + i;
            double sum = 0;
            for (int k = 0; k < d; k++)
            {
                long s = j * d + k;
                if (s >= 0 && s < mono.Length) sum += mono[(int)s];
            }
            buffer[i] = (float)(sum / d);
        }
        var flux = new float[frames];
        var lowFlux = new float[frames];
        var level = new float[frames];
        env.Compute(buffer, 0, frames, flux, lowFlux, level);
        return (flux, lowFlux, level, framing);
    }

    private void Spectrum(ReadOnlySpan<float> samples, float[] logMag, out double rms)
    {
        int n = _framing.WindowSize;
        double energy = 0;
        for (int i = 0; i < n; i++)
        {
            double v = samples[i];
            energy += v * v;
            _re[i] = v * _window[i];
            _im[i] = 0;
        }
        rms = Math.Sqrt(energy / n);
        _fft.Forward(_re, _im);
        for (int k = 0; k < logMag.Length; k++)
        {
            double mag = Math.Sqrt(_re[k] * _re[k] + _im[k] * _im[k]);
            logMag[k] = (float)Math.Log(1 + mag);
        }
    }
}
