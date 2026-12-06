namespace StemSplitter.Core.Tests.Tempo;

/// <summary>
/// Drum tracks made from code, with the exact sample of every beat known: a pitched-down sine kick, a noise snare and
/// a short high hat, laid on a beat list. Deterministic (seeded noise).
/// </summary>
internal static class SyntheticDrums
{
    public const int Sr = 44100;

    /// <summary>Beats (seconds) at a steady tempo from <paramref name="first"/> until <paramref name="seconds"/>.</summary>
    public static double[] Steady(double bpm, double seconds, double first = 0.25)
    {
        var list = new List<double>();
        for (double t = first; t < seconds - 0.05; t += 60 / bpm) list.Add(t);
        return list.ToArray();
    }

    /// <summary>Beats (seconds) of a tempo that moves linearly from <paramref name="from"/> to <paramref name="to"/> bpm over the track.</summary>
    public static double[] Ramp(double from, double to, double seconds, double first = 0.25)
    {
        var list = new List<double> { first };
        double phase = 0, t = first, dt = 1.0 / Sr;
        while (t < seconds - 0.05)
        {
            double bpm = from + (to - from) * (t / seconds);
            phase += bpm / 60 * dt;
            t += dt;
            if (phase >= 1)
            {
                phase -= 1;
                list.Add(t);
            }
        }
        return list.ToArray();
    }

    /// <summary>
    /// A rock-style pattern on the beats: kick on beats 1 and 3, snare on 2 and 4, a hat on every beat and between beats
    /// (at <paramref name="swing"/> of the way to the next beat: 0.5 straight, 2/3 swung; 0 for no off-beat hat).
    /// </summary>
    public static float[] Render(double[] beats, double seconds, double swing = 0.5, double hatLevel = 0.2, int seed = 1,
        bool kickEveryBeat = false, double snareLevel = 0.5, double jitterMs = 0, bool twoStep = false)
    {
        var y = new float[(int)(seconds * Sr)];
        var rng = new Random(seed);
        double J() => jitterMs <= 0 ? 0 : Gaussian(rng) * jitterMs / 1000;
        double V() => jitterMs <= 0 ? 1 : 0.75 + 0.25 * rng.NextDouble();
        for (int i = 0; i < beats.Length; i++)
        {
            double next = i + 1 < beats.Length ? beats[i + 1] : beats[i] + (beats[i] - beats[Math.Max(0, i - 1)]);
            if (twoStep)
            {
                // Drum and bass: kick on 1, snare on 2 and 4, a kick on the "and" of 3.
                int inBar = i % 4;
                if (inBar == 0) Kick(y, beats[i] + J(), V());
                if (inBar is 1 or 3) Snare(y, beats[i] + J(), rng, snareLevel * V());
                if (inBar == 2) Kick(y, beats[i] + 0.5 * (next - beats[i]) + J(), V());
            }
            else
            {
                bool kick = kickEveryBeat || i % 2 == 0;
                if (kick) Kick(y, beats[i] + J(), V());
                if (i % 2 == 1) Snare(y, beats[i] + J(), rng, snareLevel * V());
            }
            Hat(y, beats[i] + J(), rng, hatLevel * V());
            if (swing > 0 && i + 1 < beats.Length) Hat(y, beats[i] + swing * (next - beats[i]) + J(), rng, hatLevel * 0.7 * V());
        }
        return y;
    }

    /// <summary>Adds <paramref name="b"/> into <paramref name="a"/> (to the shorter length) and returns <paramref name="a"/>.</summary>
    public static float[] Mix(float[] a, float[] b, double gain = 1)
    {
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++) a[i] += (float)(b[i] * gain);
        return a;
    }

    private static double Gaussian(Random rng) =>
        Math.Sqrt(-2 * Math.Log(1 - rng.NextDouble())) * Math.Cos(2 * Math.PI * rng.NextDouble());

    /// <summary>Hits at the given times (seconds), each a kick and a snare together: for irregular (rubato) material.</summary>
    public static float[] Hits(IEnumerable<double> times, double seconds, int seed = 1)
    {
        var y = new float[(int)(seconds * Sr)];
        var rng = new Random(seed);
        foreach (double t in times)
        {
            Kick(y, t);
            Snare(y, t, rng, 0.4);
        }
        return y;
    }

    /// <summary>Held chords with soft swells and no attacks: what a drums stem might carry from a song without drums, made loud.</summary>
    public static float[] Pads(double seconds, int seed = 1)
    {
        var y = new float[(int)(seconds * Sr)];
        var rng = new Random(seed);
        double[] freqs = [220, 277.2, 329.6, 440];
        double t0 = 0;
        while (t0 < seconds)
        {
            double len = 2 + rng.NextDouble() * 3;
            double f0 = freqs[rng.Next(freqs.Length)] * (rng.Next(2) == 0 ? 1 : 0.75);
            int a = (int)(t0 * Sr), b = Math.Min(y.Length, (int)((t0 + len) * Sr));
            for (int i = a; i < b; i++)
            {
                double u = (i - a) / (double)(b - a);
                double env = Math.Sin(Math.PI * u); // swells in and out over the chord
                double s = 0;
                for (int h = 1; h <= 3; h++) s += Math.Sin(2 * Math.PI * f0 * h * i / Sr) / h;
                y[i] += (float)(0.2 * env * s);
            }
            t0 += len * 0.8;
        }
        return y;
    }

    /// <summary>
    /// A plucked bass line on the beats: one note a beat (and one between beats when <paramref name="eighths"/>), its
    /// root changing every bar through a four-chord progression. No drums: what a <c>bass</c> stem carries.
    /// </summary>
    public static float[] Bass(double[] beats, double seconds, bool eighths = false, int seed = 1)
    {
        var y = new float[(int)(seconds * Sr)];
        var rng = new Random(seed);
        double[] roots = [55, 43.65, 49, 41.2]; // A1, F1, G1, E1
        for (int i = 0; i < beats.Length; i++)
        {
            double f = roots[i / 4 % roots.Length];
            double next = i + 1 < beats.Length ? beats[i + 1] : beats[i] + (beats[i] - beats[Math.Max(0, i - 1)]);
            Pluck(y, beats[i], f, 0.5 * (0.85 + 0.15 * rng.NextDouble()), 0.35);
            if (eighths) Pluck(y, beats[i] + 0.5 * (next - beats[i]), f * 2, 0.3, 0.2);
        }
        return y;
    }

    /// <summary>
    /// Strummed chords on <paramref name="times"/> (seconds): six strings a few milliseconds apart, ringing for most of a
    /// second. On a steady beat list it is a rhythm guitar; on irregular times it is rubato.
    /// </summary>
    public static float[] Chords(IReadOnlyList<double> times, double seconds, int seed = 1)
    {
        var y = new float[(int)(seconds * Sr)];
        var rng = new Random(seed);
        double[][] shapes =
        [
            [110, 164.8, 220, 277.2, 329.6, 440],   // A
            [87.3, 130.8, 174.6, 220, 261.6, 349.2], // F
            [98, 146.8, 196, 246.9, 293.7, 392],    // G
            [82.4, 123.5, 164.8, 207.7, 246.9, 329.6], // E
        ];
        for (int i = 0; i < times.Count; i++)
        {
            var shape = shapes[i / 4 % shapes.Length];
            double gain = 0.12 * (0.8 + 0.2 * rng.NextDouble());
            for (int s = 0; s < shape.Length; s++) Pluck(y, times[i] + s * 0.002, shape[s], gain, 0.6);
        }
        return y;
    }

    /// <summary>A plucked note: a fast attack, an exponential decay of <paramref name="decay"/> seconds, three harmonics.</summary>
    private static void Pluck(float[] y, double at, double freq, double gain, double decay)
    {
        int start = (int)Math.Round(at * Sr);
        int n = (int)(3 * decay * Sr);
        // The harmonics by rotating phasors (a sine per sample would make the parts slow to build).
        double c1 = Math.Cos(2 * Math.PI * freq / Sr), s1 = Math.Sin(2 * Math.PI * freq / Sr);
        double re = 1, im = 0, fall = Math.Exp(-1.0 / (decay * Sr)), env = 1;
        for (int i = 0; i < n && start + i < y.Length; i++)
        {
            double re2 = re * re - im * im, im2 = 2 * re * im;     // the second harmonic
            double im3 = im2 * re + re2 * im;                      // the third
            if (start + i >= 0)
            {
                double attack = Math.Min(1, i / (0.003 * Sr));
                y[start + i] += (float)(gain * attack * env * (im + 0.5 * im2 + 0.25 * im3));
            }
            (re, im) = (re * c1 - im * s1, re * s1 + im * c1);
            env *= fall;
        }
    }

    /// <summary>Silences <paramref name="y"/> from <paramref name="from"/> to <paramref name="to"/> seconds (a break), in place.</summary>
    public static float[] Silence(float[] y, double from, double to)
    {
        int a = Math.Max(0, (int)(from * Sr)), b = Math.Min(y.Length, (int)(to * Sr));
        Array.Clear(y, a, Math.Max(0, b - a));
        return y;
    }

    /// <summary>White noise at a level (RMS).</summary>
    public static float[] Noise(double seconds, double rms, int seed = 1)
    {
        var y = new float[(int)(seconds * Sr)];
        var rng = new Random(seed);
        for (int i = 0; i < y.Length; i++) y[i] = (float)((rng.NextDouble() * 2 - 1) * rms * Math.Sqrt(3));
        return y;
    }

    public static float[] Scale(float[] y, double gain)
    {
        var z = new float[y.Length];
        for (int i = 0; i < y.Length; i++) z[i] = (float)(y[i] * gain);
        return z;
    }

    private static void Kick(float[] y, double at, double gain = 1)
    {
        int start = (int)Math.Round(at * Sr);
        int n = (int)(0.25 * Sr);
        double phase = 0;
        for (int i = 0; i < n && start + i < y.Length; i++)
        {
            if (start + i < 0) continue;
            double t = (double)i / Sr;
            double f = 50 + 70 * Math.Exp(-t / 0.03);
            phase += 2 * Math.PI * f / Sr;
            double env = Math.Min(1, t / 0.002) * Math.Exp(-t / 0.12);
            y[start + i] += (float)(0.8 * gain * env * Math.Sin(phase));
        }
    }

    private static void Snare(float[] y, double at, Random rng, double level)
    {
        int start = (int)Math.Round(at * Sr);
        int n = (int)(0.2 * Sr);
        for (int i = 0; i < n && start + i < y.Length; i++)
        {
            if (start + i < 0) continue;
            double t = (double)i / Sr;
            double env = Math.Min(1, t / 0.001) * Math.Exp(-t / 0.07);
            double v = (rng.NextDouble() * 2 - 1) * 0.8 + 0.4 * Math.Sin(2 * Math.PI * 185 * t);
            y[start + i] += (float)(level * env * v);
        }
    }

    private static void Hat(float[] y, double at, Random rng, double level)
    {
        int start = (int)Math.Round(at * Sr);
        int n = (int)(0.06 * Sr);
        double prev = 0;
        for (int i = 0; i < n && start + i < y.Length; i++)
        {
            if (start + i < 0) continue;
            double t = (double)i / Sr;
            double env = Math.Min(1, t / 0.0005) * Math.Exp(-t / 0.015);
            double w = rng.NextDouble() * 2 - 1;
            double hp = w - prev; // a crude high pass
            prev = w;
            y[start + i] += (float)(level * env * hp);
        }
    }
}
