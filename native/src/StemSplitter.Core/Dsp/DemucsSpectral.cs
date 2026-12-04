namespace StemSplitter.Core.Dsp;

/// <summary>
/// HTDemucs' spectrogram (<c>_spec</c> plus <c>_magnitude</c>) and its inverse (<c>_mask</c> plus <c>_ispec</c>) for one
/// fixed window length, in managed code. The native engine runs the network on an accelerator and these two steps
/// around it, on the CPU, exactly as demucs does on MPS (it moves the tensor to the CPU for <c>torch.stft</c>).
/// </summary>
/// <remarks>
/// <para>Confirmed line by line against demucs 4.0.1 (<c>demucs/htdemucs.py</c>, <c>demucs/spec.py</c>); the details are
/// in <c>docs/native-engine-spike.md</c>, "STFT details confirmed from source", and golden vectors from
/// <c>scripts/make_golden.py --spectral</c> pin them (<c>native/golden/dsp/</c>).</para>
/// <para><c>_spec(x)</c>, x planar [2, L]: <c>hop = nfft / 4</c>, <c>le = ceil(L / hop)</c>, <c>pad = hop / 2 * 3</c>.
/// Reflect-pad by <c>pad</c> on the left and <c>pad + le * hop - L</c> on the right, then <c>torch.stft</c> with a
/// periodic Hann window, <c>normalized</c> (scale <c>1 / sqrt(nfft)</c>), <c>center</c> with reflect padding of
/// <c>nfft / 2</c>: <c>nfft / 2 + 1</c> bins by <c>le + 4</c> frames. Drop the Nyquist bin and keep frames 2 to
/// <c>le + 1</c>. Complex-as-channels layout: channel <c>2c</c> is the real part of audio channel c, <c>2c + 1</c> the
/// imaginary part, so the spectrogram is float32 [4, nfft / 2, le].</para>
/// <para><c>_ispec(z, L)</c>: append a zero Nyquist bin and two zero frames on each side, <c>torch.istft</c> (each frame
/// times <c>sqrt(nfft)</c>, inverse real FFT which ignores the imaginary part of DC, window, overlap-add, divide by the
/// overlap-added squared window of all <c>le + 4</c> frames, drop <c>nfft / 2</c> samples for center), then keep
/// <c>pad</c> to <c>pad + L</c>.</para>
/// <para>The two real channels share one complex FFT in both directions (left as the real part, right as the
/// imaginary part). Arithmetic is in double precision; outputs are float32. Frames run in parallel blocks.</para>
/// <para>Not thread-safe: one call at a time per instance (the native model owns one and calls it under its lock).</para>
/// </remarks>
public sealed class DemucsSpectral
{
    /// <summary>HTDemucs' FFT size.</summary>
    public const int DefaultNfft = 4096;

    // Frames per parallel task. At least 3: a block's overlap-add tail (nfft - hop = 3 hops) must end inside the next block.
    private const int Block = 16;

    private readonly ComplexFft _fft;
    private readonly double[] _window;
    private readonly int[] _padIndex;      // centered-padded index -> sample index of the window
    private readonly float[] _invEnvelope; // 1 / overlap-added squared window, per output sample
    private readonly int _blocks;
    private readonly int _blockLength;     // overlap-add span of one block of frames
    private double[][]? _ola;              // [source * blocks + block] -> [2 * _blockLength], reused between calls

    /// <summary>Builds the tables for windows of <paramref name="segmentSamples"/> samples.</summary>
    /// <param name="segmentSamples">The model window, 343980 for htdemucs. At least <paramref name="nfft"/>.</param>
    /// <param name="nfft">FFT size; a power of two. The hop is a quarter of it, as HTDemucs asserts.</param>
    public DemucsSpectral(int segmentSamples, int nfft = DefaultNfft)
    {
        if (nfft < 8 || (nfft & (nfft - 1)) != 0) throw new ArgumentOutOfRangeException(nameof(nfft), nfft, "nfft must be a power of two.");
        if (segmentSamples < nfft) throw new ArgumentOutOfRangeException(nameof(segmentSamples), segmentSamples, $"The window must be at least {nfft} samples (reflect padding needs it).");

        SegmentSamples = segmentSamples;
        Nfft = nfft;
        Hop = nfft / 4;
        Bins = nfft / 2;
        Frames = (segmentSamples + Hop - 1) / Hop;
        Pad = Hop / 2 * 3;
        int padded = Frames * Hop + 2 * Pad;
        int centered = padded + nfft;
        int allFrames = Frames + 4;

        _fft = new ComplexFft(nfft);
        _window = new double[nfft];
        for (int n = 0; n < nfft; n++) _window[n] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * n / nfft); // periodic Hann

        // The two reflect pads composed: demucs' pad1d around the window, then stft's center pad around that.
        _padIndex = new int[centered];
        for (int i = 0; i < centered; i++) _padIndex[i] = Reflect(Reflect(i - nfft / 2, padded) - Pad, segmentSamples);

        var envelope = new double[(allFrames - 1) * Hop + nfft];
        for (int t = 0; t < allFrames; t++)
            for (int n = 0; n < nfft; n++) envelope[t * Hop + n] += _window[n] * _window[n];
        _invEnvelope = new float[segmentSamples];
        int offset = nfft / 2 + Pad;
        for (int j = 0; j < segmentSamples; j++) _invEnvelope[j] = (float)(1.0 / Math.Max(envelope[offset + j], 1e-11));

        _blocks = (Frames + Block - 1) / Block;
        _blockLength = (Block - 1) * Hop + nfft;
    }

    /// <summary>The window length L.</summary>
    public int SegmentSamples { get; }

    /// <summary>FFT size.</summary>
    public int Nfft { get; }

    /// <summary>Hop, <c>nfft / 4</c>.</summary>
    public int Hop { get; }

    /// <summary>Frequency bins kept, <c>nfft / 2</c> (the Nyquist bin is dropped).</summary>
    public int Bins { get; }

    /// <summary>Frames kept, <c>ceil(L / hop)</c>.</summary>
    public int Frames { get; }

    /// <summary>demucs' extra reflect padding, <c>hop / 2 * 3</c>.</summary>
    public int Pad { get; }

    /// <summary>Length of one spectrogram, <c>4 * Bins * Frames</c> (four real channels: re and im of two audio channels).</summary>
    public int SpecLength => 4 * Bins * Frames;

    /// <summary>
    /// <c>_spec</c> then <c>_magnitude</c>: <paramref name="mix"/> planar float32 [2, L] to <paramref name="spec"/>
    /// float32 [4, Bins, Frames].
    /// </summary>
    public void Spec(ReadOnlyMemory<float> mix, Memory<float> spec)
    {
        if (mix.Length != 2 * SegmentSamples) throw new ArgumentException($"Expected {2 * SegmentSamples} mix samples, got {mix.Length}.", nameof(mix));
        if (spec.Length != SpecLength) throw new ArgumentException($"Expected a spectrogram of {SpecLength} values, got {spec.Length}.", nameof(spec));

        double scale = 1.0 / Math.Sqrt(Nfft);
        int seg = SegmentSamples, bins = Bins, frames = Frames, nfft = Nfft, hop = Hop;
        Parallel.For(0, _blocks, block =>
        {
            var x = mix.Span;
            var dst = spec.Span;
            var re = new double[nfft];
            var im = new double[nfft];
            int f1 = Math.Min(frames, (block + 1) * Block);
            for (int f = block * Block; f < f1; f++)
            {
                int at = (f + 2) * hop;
                for (int n = 0; n < nfft; n++)
                {
                    int src = _padIndex[at + n];
                    re[n] = _window[n] * x[src];
                    im[n] = _window[n] * x[seg + src];
                }
                _fft.Forward(re, im);
                for (int k = 0; k < bins; k++)
                {
                    int nk = (nfft - k) & (nfft - 1);
                    // Z = L + iR, so L[k] = (Z[k] + conj Z[N - k]) / 2 and R[k] = (Z[k] - conj Z[N - k]) / 2i.
                    double lr = 0.5 * (re[k] + re[nk]), li = 0.5 * (im[k] - im[nk]);
                    double rr = 0.5 * (im[k] + im[nk]), ri = -0.5 * (re[k] - re[nk]);
                    dst[(0 * bins + k) * frames + f] = (float)(lr * scale);
                    dst[(1 * bins + k) * frames + f] = (float)(li * scale);
                    dst[(2 * bins + k) * frames + f] = (float)(rr * scale);
                    dst[(3 * bins + k) * frames + f] = (float)(ri * scale);
                }
            }
        });
    }

    /// <summary>
    /// <c>_mask</c> then <c>_ispec</c> for every source: <paramref name="specOut"/> float32 [S, 4, Bins, Frames] (the
    /// network's <c>spec_out</c>) to <paramref name="wave"/> planar float32 [S, 2, L], overwritten.
    /// </summary>
    public void ISpec(ReadOnlyMemory<float> specOut, int sources, Memory<float> wave)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sources, 1);
        if (specOut.Length != sources * SpecLength) throw new ArgumentException($"Expected {sources * SpecLength} spectrogram values, got {specOut.Length}.", nameof(specOut));
        if (wave.Length != sources * 2 * SegmentSamples) throw new ArgumentException($"Expected {sources * 2 * SegmentSamples} output samples, got {wave.Length}.", nameof(wave));

        int blocks = _blocks, blockLength = _blockLength;
        if (_ola is null || _ola.Length < sources * blocks)
        {
            _ola = new double[sources * blocks][];
            for (int i = 0; i < _ola.Length; i++) _ola[i] = new double[2 * blockLength];
        }
        var ola = _ola;
        int bins = Bins, frames = Frames, nfft = Nfft, hop = Hop, specLength = SpecLength;
        double scale = Math.Sqrt(nfft) / nfft; // normalized istft: times sqrt(N); the inverse real FFT divides by N

        // Pass 1: each (source, block of frames) overlap-adds its frames into its own buffer, so no two tasks write
        // the same memory.
        Parallel.For(0, sources * blocks, task =>
        {
            int s = task / blocks, block = task % blocks;
            var src = specOut.Span.Slice(s * specLength, specLength);
            var buf = ola[task];
            Array.Clear(buf);
            var re = new double[nfft];
            var im = new double[nfft];
            int f0 = block * Block, f1 = Math.Min(frames, f0 + Block);
            for (int f = f0; f < f1; f++)
            {
                // Z[k] = L[k] + i R[k], with the Hermitian extension of L and R; the Nyquist bin is the zero _ispec adds.
                Array.Clear(re);
                Array.Clear(im);
                for (int k = 0; k < bins; k++)
                {
                    double lr = src[(0 * bins + k) * frames + f];
                    double li = src[(1 * bins + k) * frames + f];
                    double rr = src[(2 * bins + k) * frames + f];
                    double ri = src[(3 * bins + k) * frames + f];
                    if (k == 0) { li = 0; ri = 0; } // the inverse real FFT ignores the imaginary part of DC
                    re[k] = lr - ri; im[k] = li + rr;
                    if (k > 0)
                    {
                        int nk = nfft - k; // conj(L) + i conj(R)
                        re[nk] = lr + ri; im[nk] = -li + rr;
                    }
                }
                _fft.Inverse(re, im);
                int at = (f - f0) * hop;
                for (int n = 0; n < nfft; n++)
                {
                    double w = _window[n] * scale;
                    buf[at + n] += re[n] * w;
                    buf[blockLength + at + n] += im[n] * w;
                }
            }
        });

        // Pass 2: each block's own span of output, plus the tail of the block before it, divided by the envelope.
        // Block b starts at overlap-add index (b * Block + 2) * hop; output sample j sits at nfft / 2 + pad + j.
        int offset = nfft / 2 + Pad, seg = SegmentSamples, own = Block * hop;
        Parallel.For(0, sources * blocks, task =>
        {
            int s = task / blocks, block = task % blocks;
            var dst = wave.Span;
            int start = (block * Block + 2) * hop;
            int end = block == blocks - 1 ? start + blockLength : start + own;
            int j0 = Math.Max(0, start - offset), j1 = Math.Min(seg, end - offset);
            var cur = ola[task];
            double[]? prev = block > 0 ? ola[task - 1] : null;
            int prevStart = start - own;
            for (int c = 0; c < 2; c++)
            {
                var outRow = dst.Slice((s * 2 + c) * seg, seg);
                int ci = c * blockLength;
                for (int j = j0; j < j1; j++)
                {
                    int g = offset + j;
                    double v = cur[ci + g - start];
                    if (prev is not null && g - prevStart < blockLength) v += prev[ci + g - prevStart];
                    outRow[j] = (float)v * _invEnvelope[j];
                }
            }
        });
    }

    /// <summary>torch's reflect padding: mirrors around index 0 and n - 1 without repeating the edge sample.</summary>
    private static int Reflect(int i, int n)
    {
        if (i < 0) return -i;
        if (i >= n) return 2 * (n - 1) - i;
        return i;
    }
}
