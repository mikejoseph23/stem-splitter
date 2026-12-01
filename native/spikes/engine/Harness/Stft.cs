namespace Harness;

/// <summary>
/// HTDemucs' spectrogram and inverse for one fixed window, in C#.
///
/// Confirmed against demucs 4.0.1 (venv: demucs/htdemucs.py, demucs/spec.py):
///
/// _spec(x), x = [2, 343980]:
///   hl = 1024, nfft = 4096, le = ceil(343980 / 1024) = 336, pad = hl / 2 * 3 = 1536
///   x = reflect-pad(x, left 1536, right 1536 + le*hl - L = 1620)          -> 347136
///   spectro: torch.stft(n_fft 4096, hop 1024, periodic Hann(4096), normalized=True
///            (scale 1/sqrt(4096) = 1/64), center=True, pad_mode reflect (2048 each side))
///            -> 2049 bins x 340 frames; drop the Nyquist bin; keep frames 2 .. 2+336.
/// _magnitude (cac=True): view_as_real(z).permute(0,1,4,2,3).reshape(B, C*2, F, T)
///   -> channel = 2 * audio_channel + {0 real, 1 imag}.
/// _mask (cac=True): m.view(B, S, C, 2, F, T) as (real, imag) -> complex.
/// _ispec(z, 343980): pad one zero Nyquist bin, pad two zero frames each side (340 frames),
///   le = 1024 * 336 + 2 * 1536 = 347136, torch.istft(n_fft 4096, hop 1024, Hann, normalized,
///   center, length le) then x[..., 1536 : 1536 + 343980].
///   torch.istft: frame = irfft(X * sqrt(N)) * window, overlap-add, divide by the OLA of
///   window^2, drop n_fft/2 samples at the start (center). irfft ignores imag(DC).
/// </summary>
public sealed class HtdemucsStft
{
    public const int Seg = 343980;
    public const int NFft = 4096;
    public const int Hop = 1024;
    public const int Bins = NFft / 2;                  // 2048 (Nyquist dropped)
    public const int Frames = (Seg + Hop - 1) / Hop;   // 336
    const int Pad = Hop / 2 * 3;                        // 1536
    const int Padded = Frames * Hop + 2 * Pad;          // 347136
    const int Centered = Padded + NFft;                 // 351232 (stft center pad)
    const int AllFrames = Frames + 4;                   // 340

    readonly double[] _win = new double[NFft];
    readonly double[] _cos = new double[NFft / 2];
    readonly double[] _sin = new double[NFft / 2];
    readonly int[] _rev = new int[NFft];
    readonly float[] _invEnv;                            // 1 / OLA(win^2) over the kept range

    public HtdemucsStft()
    {
        for (int n = 0; n < NFft; n++) _win[n] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * n / NFft);
        for (int k = 0; k < NFft / 2; k++)
        {
            _cos[k] = Math.Cos(2 * Math.PI * k / NFft);
            _sin[k] = Math.Sin(2 * Math.PI * k / NFft);
        }
        int bits = (int)Math.Log2(NFft);
        for (int i = 0; i < NFft; i++)
        {
            int r = 0;
            for (int b = 0; b < bits; b++) r |= ((i >> b) & 1) << (bits - 1 - b);
            _rev[i] = r;
        }
        var env = new double[(AllFrames - 1) * Hop + NFft];
        for (int t = 0; t < AllFrames; t++)
            for (int n = 0; n < NFft; n++) env[t * Hop + n] += _win[n] * _win[n];
        _invEnv = new float[Seg];
        for (int j = 0; j < Seg; j++) _invEnv[j] = (float)(1.0 / Math.Max(env[NFft / 2 + Pad + j], 1e-11));
    }

    /// <summary>In-place radix-2 FFT. sign -1 forward, +1 inverse (unscaled).</summary>
    void Fft(double[] re, double[] im, int sign)
    {
        for (int i = 0; i < NFft; i++)
        {
            int j = _rev[i];
            if (j > i) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
        }
        for (int size = 2; size <= NFft; size <<= 1)
        {
            int half = size >> 1, step = NFft / size;
            for (int start = 0; start < NFft; start += size)
            {
                for (int k = 0; k < half; k++)
                {
                    double wr = _cos[k * step], wi = sign * _sin[k * step];
                    int a = start + k, b = a + half;
                    double tr = re[b] * wr - im[b] * wi, ti = re[b] * wi + im[b] * wr;
                    re[b] = re[a] - tr; im[b] = im[a] - ti;
                    re[a] += tr; im[a] += ti;
                }
            }
        }
    }

    static int Reflect(int i, int n)
    {
        // torch reflect padding (edge sample not repeated); single bounce is enough here.
        if (i < 0) return -i;
        if (i >= n) return 2 * (n - 1) - i;
        return i;
    }

    /// <summary>mix planar [2, Seg] -> spec [4, Bins, Frames] (cac channels).</summary>
    public void Spec(ReadOnlySpan<float> mix, float[] spec)
    {
        // Two reflect pads composed: demucs pad1d then stft's center pad.
        var q = new float[2][];
        for (int c = 0; c < 2; c++)
        {
            var x = mix.Slice(c * Seg, Seg);
            var p = new float[Padded];
            for (int i = 0; i < Padded; i++) p[i] = x[Reflect(i - Pad, Seg)];
            var qc = new float[Centered];
            for (int i = 0; i < Centered; i++) qc[i] = p[Reflect(i - NFft / 2, Padded)];
            q[c] = qc;
        }
        const double scale = 1.0 / 64.0; // 1 / sqrt(4096)
        Parallel.For(0, Frames, () => (new double[NFft], new double[NFft]), (f, _, buf) =>
        {
            var (re, im) = buf;
            int t = f + 2, at = t * Hop;
            for (int n = 0; n < NFft; n++) { re[n] = _win[n] * q[0][at + n]; im[n] = _win[n] * q[1][at + n]; }
            Fft(re, im, -1);
            for (int k = 0; k < Bins; k++)
            {
                int nk = (NFft - k) & (NFft - 1);
                // Z = L + iR  ->  L[k] = (Z[k] + conj Z[N-k]) / 2,  R[k] = (Z[k] - conj Z[N-k]) / 2i
                double lr = 0.5 * (re[k] + re[nk]), li = 0.5 * (im[k] - im[nk]);
                double rr = 0.5 * (im[k] + im[nk]), ri = -0.5 * (re[k] - re[nk]);
                spec[((0 * 2 + 0) * Bins + k) * Frames + f] = (float)(lr * scale);
                spec[((0 * 2 + 1) * Bins + k) * Frames + f] = (float)(li * scale);
                spec[((1 * 2 + 0) * Bins + k) * Frames + f] = (float)(rr * scale);
                spec[((1 * 2 + 1) * Bins + k) * Frames + f] = (float)(ri * scale);
            }
            return buf;
        }, _ => { });
    }

    /// <summary>
    /// specOut [S, 4, Bins, Frames] -> waveform added into dest planar [S, 2, Seg].
    /// </summary>
    public void ISpecAdd(ReadOnlySpan<float> specOutSpan, int sources, Span<float> dest)
    {
        var specOut = specOutSpan.ToArray();
        var outs = new float[sources][];
        Parallel.For(0, sources, s =>
        {
            var ola = new double[2][];
            ola[0] = new double[(AllFrames - 1) * Hop + NFft];
            ola[1] = new double[(AllFrames - 1) * Hop + NFft];
            var re = new double[NFft];
            var im = new double[NFft];
            int bs = s * 4 * Bins * Frames;
            for (int f = 0; f < Frames; f++)
            {
                // Z[k] = L[k] + i R[k] with Hermitian extension of L and R.
                Array.Clear(re); Array.Clear(im);
                for (int k = 0; k < Bins; k++)
                {
                    double lr = specOut[bs + ((0 * 2 + 0) * Bins + k) * Frames + f];
                    double li = specOut[bs + ((0 * 2 + 1) * Bins + k) * Frames + f];
                    double rr = specOut[bs + ((1 * 2 + 0) * Bins + k) * Frames + f];
                    double ri = specOut[bs + ((1 * 2 + 1) * Bins + k) * Frames + f];
                    if (k == 0) { li = 0; ri = 0; }
                    re[k] = lr - ri; im[k] = li + rr;
                    if (k > 0)
                    {
                        int nk = NFft - k;  // conj(L) + i conj(R)
                        re[nk] = lr + ri; im[nk] = -li + rr;
                    }
                }
                // Nyquist bin (k = 2048) is the zero padding _ispec adds.
                Fft(re, im, +1);
                int at = (f + 2) * Hop;
                const double scale = 64.0 / NFft; // sqrt(N) (normalized) * 1/N (irfft)
                for (int n = 0; n < NFft; n++)
                {
                    double w = _win[n] * scale;
                    ola[0][at + n] += re[n] * w;
                    ola[1][at + n] += im[n] * w;
                }
            }
            var o = new float[2 * Seg];
            int off = NFft / 2 + Pad;
            for (int c = 0; c < 2; c++)
                for (int j = 0; j < Seg; j++) o[c * Seg + j] = (float)ola[c][off + j] * _invEnv[j];
            outs[s] = o;
        });
        for (int s = 0; s < sources; s++)
        {
            var d = dest.Slice(s * 2 * Seg, 2 * Seg);
            var o = outs[s];
            for (int j = 0; j < o.Length; j++) d[j] += o[j];
        }
    }
}
