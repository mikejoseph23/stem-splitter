namespace StemSplitter.Platform.Mac.Capture;

/// <summary>
/// Converts interleaved stereo audio from one sample rate to another by linear interpolation, keeping its position between
/// calls. It exists for one case: the output device changes in the middle of a capture and the rebuilt tap runs at another
/// rate, while the session was started at the first rate and cannot be told. A rare, transient case, so this is not
/// high-fidelity; the session's own resampler does the real conversion to 44.1 kHz.
/// </summary>
internal sealed class LinearRateAdapter
{
    private readonly double _step;      // source frames consumed per output frame
    private double _pos;                // position within [prev, current] in source frames, 0 at prev
    private float _prevL, _prevR;
    private bool _primed;

    /// <summary>Builds an adapter from <paramref name="sourceRate"/> to <paramref name="targetRate"/>.</summary>
    public LinearRateAdapter(double sourceRate, double targetRate) => _step = sourceRate / targetRate;

    /// <summary>The most source frames that <paramref name="outputFrames"/> output frames can consume (size the input buffer with this).</summary>
    public int MaxSourceFrames(int outputFrames) => (int)Math.Ceiling(outputFrames * _step) + 2;

    /// <summary>The most output frames <paramref name="sourceFrames"/> source frames can produce (size the output buffer with this).</summary>
    public int MaxOutputFrames(int sourceFrames) => (int)Math.Ceiling(sourceFrames / _step) + 2;

    /// <summary>
    /// Converts <paramref name="source"/> (interleaved stereo) into <paramref name="output"/> and returns the floats written.
    /// All of <paramref name="source"/> is consumed; <paramref name="output"/> must hold <c>2 * MaxOutputFrames</c> floats or
    /// the excess is dropped.
    /// </summary>
    public int Process(ReadOnlySpan<float> source, Span<float> output)
    {
        int frames = source.Length / 2;
        int written = 0;
        for (int i = 0; i < frames; i++)
        {
            float l = source[i * 2], r = source[i * 2 + 1];
            if (!_primed)
            {
                _prevL = l; _prevR = r; _primed = true;
                continue;
            }
            // _pos is the output position relative to _prev; the segment [prev, current] spans 0..1.
            while (_pos < 1.0 && written + 2 <= output.Length)
            {
                float t = (float)_pos;
                output[written++] = _prevL + (l - _prevL) * t;
                output[written++] = _prevR + (r - _prevR) * t;
                _pos += _step;
            }
            _pos -= 1.0;
            _prevL = l; _prevR = r;
        }
        return written;
    }
}
