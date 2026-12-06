using System.Numerics;

namespace StemSplitter.Core.Tempo;

/// <summary>What the beat tracker found in an onset envelope.</summary>
/// <param name="Bpm">The average tempo of the beats (beats per minute), or 0 when nothing was analysed.</param>
/// <param name="Confidence">0 to 1: how steady and clear the beat is. 0 for silence or too little audio.</param>
/// <param name="Beats">Beat positions in (fractional) frames, ascending, over every analysed stretch.</param>
/// <param name="Strength">The confidence where each beat is (0 to 1), one per beat: low in a passage without a steady beat.</param>
public sealed record TempoEstimate(double Bpm, double Confidence, IReadOnlyList<double> Beats, IReadOnlyList<double> Strength)
{
    /// <summary>Nothing found.</summary>
    public static TempoEstimate None { get; } = new(0, 0, [], []);
}

/// <summary>
/// Finds the tempo and the beats in an onset envelope. The tempo comes from the autocorrelation of the envelope in
/// overlapping eight second windows: the strongest periodicity picks a pulse, its octave is chosen to sit between about
/// 70 and 180 bpm unless the audio says otherwise, and the period is then followed from window to window so a song that
/// drifts or ramps keeps its grid. The beats come from a dynamic-programming tracker (Ellis 2007) that places one beat
/// near every period, on the onsets. Stretches of envelope that are not known yet (not separated) are analysed apart.
/// A tracker for the mix (<see cref="BeatSource.Mix"/>) follows the period more tightly and trusts its beats only where
/// they are also regular, because a mix has onsets off the beat that the drums do not.
/// </summary>
/// <remarks>
/// Keeps the autocorrelation of windows it has seen, so calling it again as more of the track arrives costs only the
/// new windows and the tracking pass. Not thread-safe: one instance per track, on one thread.
/// </remarks>
public sealed class BeatTracker
{
    /// <summary>The slowest tempo searched.</summary>
    public const double MinBpm = 30;

    /// <summary>The fastest tempo searched.</summary>
    public const double MaxBpm = 300;

    /// <summary>The tempo range preferred when the octave is in doubt.</summary>
    public const double PreferredLow = 70, PreferredHigh = 180;

    /// <summary>A stretch shorter than this many seconds is not analysed.</summary>
    public const double MinSeconds = 3;

    /// <summary>A frame RMS below this (about -40 dBFS) at the 90th percentile is silence: no drums.</summary>
    public const double SilenceRms = 0.01;

    private const double WindowSeconds = 8;
    private const double WindowHopSeconds = 2;
    private const double Tightness = 100;          // the tracker's penalty for a beat off the period (Ellis's alpha)
    private const double FollowRange = 0.06;       // a window's period may move this much from its neighbour's
    private const double MaxDrift = 0.2;           // and this much from the song's
    private const int RegularSpan = 8;             // intervals either side of a beat for its regularity
    private const double RegularTolerance = 0.05;  // an interval this close to the period is steady
    private const double MixFollowRange = 0.03;    // the same for the mix, whose periodicity is less clear
    private const double MixMaxDrift = 0.08;
    private const double FasterOctaveRatio = 0.35; // off-beat strength (of the on-beat) that makes the faster octave the beat

    private readonly double _fps;
    private readonly BeatSource _source;
    private readonly double _followRange;
    private readonly double _maxDrift;
    private readonly int _window;
    private readonly int _hop;
    private readonly int _lagMin;
    private readonly int _lagMax;
    private readonly Dictionary<int, Window> _cache = new();

    private sealed class Window
    {
        public required int Start { get; init; }
        public required int Length { get; init; }
        public required float[] Rho { get; init; }   // normalised autocorrelation by lag, from 0
        public required double Energy { get; init; } // variance of the envelope in the window
        public double Period { get; set; }            // the followed period (frames)
        public double Center => Start + Length / 2.0;
    }

    /// <summary>A tracker for envelopes at <paramref name="frameRate"/> frames a second, of the drums or of the mix.</summary>
    public BeatTracker(double frameRate, BeatSource source = BeatSource.Drums)
    {
        if (!(frameRate > 0)) throw new ArgumentOutOfRangeException(nameof(frameRate));
        _fps = frameRate;
        _source = source;
        _followRange = source == BeatSource.Mix ? MixFollowRange : FollowRange;
        _maxDrift = source == BeatSource.Mix ? MixMaxDrift : MaxDrift;
        _window = (int)Math.Round(WindowSeconds * frameRate);
        _hop = (int)Math.Round(WindowHopSeconds * frameRate);
        _lagMin = (int)Math.Floor(60 * frameRate / MaxBpm);
        _lagMax = (int)Math.Ceiling(60 * frameRate / MinBpm);
    }

    /// <summary>
    /// Analyses <paramref name="flux"/> (the onset envelope) where <paramref name="known"/> is true. <paramref name="lowFlux"/>
    /// is the envelope of the low and middle frequencies only (kick and snare, not hats), which decides between two
    /// octaves of the tempo; <paramref name="level"/> is each frame's RMS, for the silence test. A
    /// <paramref name="hintBpm"/> above zero (the drums' tempo, when the mix fills a stretch where they are missing) is
    /// taken as the tempo when the envelope has a peak near it, instead of choosing one.
    /// </summary>
    public TempoEstimate Analyze(ReadOnlySpan<float> flux, ReadOnlySpan<float> lowFlux, ReadOnlySpan<float> level, ReadOnlySpan<bool> known, double hintBpm = 0)
    {
        var segments = Segments(known);
        if (segments.Count == 0) return TempoEstimate.None;

        // Silence (or the faint bleed a separation leaves in a drums stem when a song has none) has no beat.
        if (Level90(level, segments) < SilenceRms) return TempoEstimate.None;

        var windows = new List<List<Window>>();
        foreach (var (a, b) in segments) windows.Add(WindowsOf(flux, a, b));
        var all = windows.SelectMany(w => w).Where(w => w.Energy > 0).ToList();
        if (all.Count == 0) return TempoEstimate.None;
        double maxEnergy = all.Max(w => w.Energy);
        all = all.Where(w => w.Energy >= 1e-4 * maxEnergy).ToList();

        int lags = all.Min(w => w.Rho.Length);
        var rho = new float[lags];
        foreach (var w in all)
            for (int l = 0; l < lags; l++) rho[l] += w.Rho[l] / all.Count;

        double period = hintBpm > 0 ? HintedPeriod(rho, hintBpm) : ChoosePeriod(rho, lowFlux, all);
        if (period <= 0) return TempoEstimate.None;

        // Follow the period through each stretch, then track the beats.
        var beats = new List<double>();
        var beatWindow = new List<double>(); // each beat's periodicity score (of the window nearest it)
        var regular = new List<double>();    // each beat's regularity (the share of steady intervals around it)
        var windowScores = new List<double>();
        double onBeat = 0, overall = 0;
        int beatCount = 0, frameCount = 0;
        for (int s = 0; s < segments.Count; s++)
        {
            var (a, b) = segments[s];
            var ws = windows[s].Where(w => w.Energy >= 1e-4 * maxEnergy).ToList();
            if (ws.Count == 0) continue;
            Follow(ws, period, _followRange, _maxDrift);
            var scores = ws.Select(Periodicity).ToArray();
            windowScores.AddRange(scores);
            var (segBeats, onsets, segPeriods) = Track(flux, a, b, ws);
            regular.AddRange(Regularity(segBeats, segPeriods));
            int k = 0;
            foreach (double t in segBeats)
            {
                while (k + 1 < ws.Count && Math.Abs(ws[k + 1].Center - t) <= Math.Abs(ws[k].Center - t)) k++;
                beatWindow.Add(scores[k]);
                int i = (int)Math.Round(t) - a;
                if ((uint)i < (uint)onsets.Length)
                {
                    float best = onsets[i];
                    if (i > 0) best = Math.Max(best, onsets[i - 1]);
                    if (i + 1 < onsets.Length) best = Math.Max(best, onsets[i + 1]);
                    onBeat += best;
                    beatCount++;
                }
            }
            foreach (float o in onsets) overall += o;
            frameCount += onsets.Length;
            beats.AddRange(segBeats);
        }
        if (beats.Count < 2 || windowScores.Count == 0) return TempoEstimate.None;

        double bpm = BpmOf(beats, _source == BeatSource.Mix ? RegularTolerance : 0.15);
        if (bpm <= 0) return TempoEstimate.None;

        // Alignment says whether the beats sit on onsets (noise has none); each window's periodicity says whether there
        // is a steady beat there (rubato, pads and noise score low). A beat's confidence is both, where it is; the
        // track's is both, in its upper quartile of windows (a song may have a break or an intro without drums).
        double align = beatCount > 0 && overall > 0 ? (onBeat / beatCount) / (overall / frameCount) : 0;
        double alignScore = Math.Clamp((align - 1.5) / 2, 0, 1);
        var sorted = windowScores.OrderBy(v => v).ToList();
        double typical = sorted[(int)(0.75 * (sorted.Count - 1))];
        double confidence = Math.Round(typical * alignScore, 3);
        var strength = beatWindow.Select(v => Math.Round(v * alignScore, 3)).ToArray();
        if (_source == BeatSource.Mix)
        {
            // The mix has onsets off the beat (syncopated bass, chords on the "and", melody), so a periodicity can be
            // clear while the beats placed on it are not: the mix is trusted only where its beats are also regular.
            var regSorted = regular.OrderBy(v => v).ToList();
            confidence = Math.Round(confidence * RegularScore(regSorted[(int)(0.75 * (regSorted.Count - 1))]), 3);
            for (int i = 0; i < strength.Length; i++) strength[i] = Math.Round(strength[i] * RegularScore(regular[i]), 3);
        }
        return new TempoEstimate(bpm, confidence, beats, strength);
    }

    /// <summary>Maps a regularity to a factor of the mix's confidence: scattered beats (below 0.6) give 0, a steady pulse (0.8 and up) 1.</summary>
    private static double RegularScore(double regularity) => Math.Clamp((regularity - 0.6) / 0.2, 0, 1);

    /// <summary>
    /// How regular the beats are around each beat, 0 to 1: the share of the intervals among the nearest
    /// <see cref="RegularSpan"/> either side that are within <see cref="RegularTolerance"/> of the period there. A clear
    /// pulse gives beats a period apart; where the tracker has to bend to reach the onsets (syncopation with no pulse
    /// under it, rubato) the intervals scatter.
    /// </summary>
    private static double[] Regularity(List<double> beats, List<double> periods)
    {
        int n = beats.Count;
        var result = new double[n];
        if (n < 2) return result;
        var steady = new double[n - 1];
        for (int i = 0; i + 1 < n; i++)
            steady[i] = Math.Abs((beats[i + 1] - beats[i]) / periods[i] - 1) <= RegularTolerance ? 1 : 0;
        for (int i = 0; i < n; i++)
        {
            int lo = Math.Max(0, i - RegularSpan), hi = Math.Min(n - 2, i + RegularSpan - 1);
            double sum = 0;
            for (int j = lo; j <= hi; j++) sum += steady[j];
            result[i] = sum / (hi - lo + 1);
        }
        return result;
    }

    /// <summary>
    /// How steady the beat is in a window, 0 to 1: its autocorrelation at the beat, two beats or four (a pattern that
    /// repeats each bar but not each beat is just as steady), mapped so rubato and noise give 0 and a groove gives 1.
    /// </summary>
    private static double Periodicity(Window w)
    {
        double best = 0;
        foreach (int m in new[] { 1, 2, 4 })
        {
            double lag = w.Period * m;
            if (lag * 1.03 >= w.Rho.Length - 2) break;
            best = Math.Max(best, PeakNear(w.Rho, lag, 0.02).Value);
        }
        return Math.Clamp((best - 0.18) / 0.25, 0, 1);
    }

    // ------------------------------------------------------------------------------------------------ windows

    private List<(int A, int B)> Segments(ReadOnlySpan<bool> known)
    {
        var list = new List<(int, int)>();
        int min = (int)Math.Ceiling(MinSeconds * _fps);
        int i = 0;
        while (i < known.Length)
        {
            if (!known[i]) { i++; continue; }
            int a = i;
            while (i < known.Length && known[i]) i++;
            if (i - a >= min) list.Add((a, i));
        }
        return list;
    }

    private static double Level90(ReadOnlySpan<float> level, List<(int A, int B)> segments)
    {
        var values = new List<float>();
        foreach (var (a, b) in segments)
            for (int i = a; i < b; i++) values.Add(level[i]);
        if (values.Count == 0) return 0;
        values.Sort();
        return values[(int)(0.9 * (values.Count - 1))];
    }

    /// <summary>Windows of the stretch: eight seconds every two (on a grid fixed to the track, so they are kept), or the whole stretch when shorter.</summary>
    private List<Window> WindowsOf(ReadOnlySpan<float> flux, int a, int b)
    {
        var list = new List<Window>();
        if (b - a < _window)
        {
            list.Add(Compute(flux, a, b - a));
            return list;
        }
        int start = (a + _hop - 1) / _hop * _hop;
        if (start - a > _hop / 2) list.Add(Compute(flux, a, _window)); // the head, before the first grid window
        for (; start + _window <= b; start += _hop)
        {
            if (!_cache.TryGetValue(start, out var w))
            {
                w = Compute(flux, start, _window);
                _cache[start] = w;
            }
            list.Add(w);
        }
        if (b - (start - _hop + _window) > _hop / 2) list.Add(Compute(flux, b - _window, _window)); // the tail
        return list;
    }

    private Window Compute(ReadOnlySpan<float> flux, int start, int length)
    {
        var x = new float[length];
        double mean = 0;
        for (int i = 0; i < length; i++) mean += flux[start + i];
        mean /= length;
        for (int i = 0; i < length; i++) x[i] = (float)(flux[start + i] - mean);
        int lags = Math.Min(2 * _lagMax + 4, length / 2);
        var rho = new float[Math.Max(lags, 1)];
        double r0 = Dot(x, x) / length;
        if (r0 > 0)
        {
            for (int l = 0; l < rho.Length; l++)
                rho[l] = (float)(Dot(x.AsSpan(0, length - l), x.AsSpan(l)) / (length - l) / r0);
        }
        return new Window { Start = start, Length = length, Rho = rho, Energy = r0 };
    }

    private static double Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        int n = Math.Min(a.Length, b.Length);
        int i = 0;
        double sum = 0;
        if (Vector.IsHardwareAccelerated && n >= Vector<float>.Count * 2)
        {
            var acc = Vector<float>.Zero;
            int step = Vector<float>.Count;
            for (; i <= n - step; i += step)
                acc += new Vector<float>(a.Slice(i, step)) * new Vector<float>(b.Slice(i, step));
            sum = Vector.Dot(acc, Vector<float>.One);
        }
        for (; i < n; i++) sum += a[i] * b[i];
        return sum;
    }

    // ------------------------------------------------------------------------------------------- the tempo

    /// <summary>
    /// The highest autocorrelation within <paramref name="range"/> (a fraction) of <paramref name="lag"/>, refined between
    /// frames. <c>Interior</c> is false when the highest is at the edge of the range (the real peak is outside it).
    /// </summary>
    private static (double Lag, double Value, bool Interior) PeakNear(float[] rho, double lag, double range)
    {
        int lo = Math.Max(1, (int)Math.Floor(lag * (1 - range)));
        int hi = Math.Min(rho.Length - 2, (int)Math.Ceiling(lag * (1 + range)));
        if (hi < lo) return (lag, 0, false);
        int best = lo;
        for (int l = lo + 1; l <= hi; l++) if (rho[l] > rho[best]) best = l;
        double y0 = rho[best - 1], y1 = rho[best], y2 = rho[best + 1];
        double den = y0 - 2 * y1 + y2;
        double shift = den < 0 ? Math.Clamp(0.5 * (y0 - y2) / den, -0.5, 0.5) : 0;
        bool interior = y1 >= y0 && y1 >= y2;
        return (best + shift, y1, interior);
    }

    private double BpmAt(double lag) => 60 * _fps / lag;

    /// <summary>The period nearest <paramref name="bpm"/>: the autocorrelation's peak within 4 % of it, else the hint itself.</summary>
    private double HintedPeriod(float[] rho, double bpm)
    {
        double lag = 60 * _fps / bpm;
        if (lag < _lagMin || lag > rho.Length - 3) return 0;
        var peak = PeakNear(rho, lag, 0.04);
        return peak.Interior && peak.Value > 0 ? peak.Lag : lag;
    }

    /// <summary>
    /// Picks the beat period (frames): the strongest pulse, then the octave of it that is musically sensible. Of the
    /// octaves in the preferred range, the slower is the beat unless the faster is the stronger periodicity, or kick and
    /// snare land halfway between the slower one's beats nearly as hard as on them (drum and bass at 174, not 87). Hats
    /// do not count for that (<paramref name="lowFlux"/> leaves them out): eighth-note hats over a 72 bpm ballad keep it at 72.
    /// </summary>
    private double ChoosePeriod(float[] rho, ReadOnlySpan<float> lowFlux, List<Window> windows)
    {
        int maxLag = Math.Min(_lagMax, rho.Length - 2);
        if (maxLag <= _lagMin) return 0;

        double bestScore = double.NegativeInfinity;
        int pulse = 0;
        for (int l = Math.Max(_lagMin, 2); l <= maxLag; l++)
        {
            if (rho[l] < rho[l - 1] || rho[l] < rho[l + 1] || rho[l] <= 0) continue; // local maxima only
            double s = rho[l] + (2 * l < rho.Length ? 0.5 * Math.Max(0, rho[2 * l]) : 0);
            double octaves = Math.Log2(BpmAt(l) / 120);
            s *= Math.Exp(-0.5 * octaves * octaves);
            if (s > bestScore) { bestScore = s; pulse = l; }
        }
        if (pulse == 0) return 0;
        double p0 = PeakNear(rho, pulse, 0.02).Lag;

        // The octave family of the pulse.
        var family = new List<(double Lag, double Rho)>();
        for (int k = -3; k <= 3; k++)
        {
            double lag = p0 * Math.Pow(2, k);
            if (lag < _lagMin || lag > maxLag) continue;
            var peak = PeakNear(rho, lag, 0.04);
            family.Add((peak.Lag, peak.Value));
        }
        var preferred = family.Where(f => BpmAt(f.Lag) is >= PreferredLow and <= PreferredHigh).OrderByDescending(f => f.Lag).ToList();
        if (preferred.Count == 0)
        {
            // Nothing in the usual range: the octave closest to it.
            return family.OrderBy(f => Math.Abs(Math.Log2(BpmAt(f.Lag) / 110))).First().Lag;
        }
        var slow = preferred[0];
        if (preferred.Count == 1) return slow.Lag;
        var fast = preferred[1];
        // The faster octave is the beat when it is the stronger periodicity, or when the off-beats are strong.
        if (fast.Rho >= slow.Rho || OffBeatRatio(lowFlux, windows, slow.Lag) >= FasterOctaveRatio) return fast.Lag;
        return slow.Lag;
    }

    /// <summary>
    /// How strong the envelope is halfway between beats of <paramref name="period"/>, as a fraction of on the beats: the
    /// envelope folded over the period, in each window, peak against the point opposite it.
    /// </summary>
    private static double OffBeatRatio(ReadOnlySpan<float> flux, List<Window> windows, double period)
    {
        int bins = Math.Max(8, (int)Math.Round(period));
        var profile = new double[bins];
        var counts = new int[bins];
        double sum = 0, weight = 0;
        foreach (var w in windows)
        {
            Array.Clear(profile);
            Array.Clear(counts);
            for (int i = 0; i < w.Length; i++)
            {
                double phase = (i % period) / period;
                int bin = Math.Min(bins - 1, (int)(phase * bins));
                profile[bin] += flux[w.Start + i];
                counts[bin]++;
            }
            for (int b = 0; b < bins; b++) profile[b] = counts[b] > 0 ? profile[b] / counts[b] : 0;
            var smooth = new double[bins];
            for (int b = 0; b < bins; b++) smooth[b] = (profile[(b + bins - 1) % bins] + 2 * profile[b] + profile[(b + 1) % bins]) / 4;
            int peak = 0;
            double floor = double.MaxValue;
            for (int b = 0; b < bins; b++)
            {
                if (smooth[b] > smooth[peak]) peak = b;
                floor = Math.Min(floor, smooth[b]);
            }
            int mid = (peak + bins / 2) % bins;
            double opposite = Math.Max(smooth[mid], Math.Max(smooth[(mid + 1) % bins], smooth[(mid + bins - 1) % bins]));
            double height = smooth[peak] - floor;
            if (height <= 0) continue;
            sum += (opposite - floor) / height * w.Energy;
            weight += w.Energy;
        }
        return weight > 0 ? sum / weight : 0;
    }

    /// <summary>
    /// Follows the period from window to window: from the window where it is clearest, each neighbour takes the peak
    /// within a few percent of the last. A window with no clear peak there (a break, a fill, a section in another feel)
    /// keeps its neighbour's, and the period never wanders more than <paramref name="maxDrift"/> from the song's
    /// (<see cref="MaxDrift"/> for the drums; less for the mix, whose periodicity is less clear).
    /// </summary>
    private static void Follow(List<Window> ws, double period, double followRange, double maxDrift)
    {
        int anchor = 0;
        double best = double.NegativeInfinity;
        for (int i = 0; i < ws.Count; i++)
        {
            var peak = PeakNear(ws[i].Rho, period, 0.04);
            if (peak.Interior && peak.Value > best) { best = peak.Value; anchor = i; }
        }
        var first = PeakNear(ws[anchor].Rho, period, 0.04);
        ws[anchor].Period = first.Interior && first.Value >= 0.1 ? first.Lag : period;
        for (int i = anchor + 1; i < ws.Count; i++) ws[i].Period = Step(ws[i], ws[i - 1].Period);
        for (int i = anchor - 1; i >= 0; i--) ws[i].Period = Step(ws[i], ws[i + 1].Period);

        double Step(Window w, double from)
        {
            var peak = PeakNear(w.Rho, from, followRange);
            bool near = Math.Abs(Math.Log(peak.Lag / period)) <= Math.Log(1 + maxDrift);
            return peak.Interior && peak.Value >= 0.1 && near ? peak.Lag : from;
        }
    }

    // ------------------------------------------------------------------------------------------- the beats

    /// <summary>
    /// The beats of one stretch: dynamic programming over the onset envelope with the followed period, then each beat
    /// moved to the onset peak beside it. Returns the beats (frames) and the normalised onset strength of the stretch.
    /// </summary>
    private (List<double> Beats, float[] Onsets, List<double> Periods) Track(ReadOnlySpan<float> flux, int a, int b, List<Window> ws)
    {
        int n = b - a;
        var onsets = new float[n];
        double mean = 0;
        for (int i = 0; i < n; i++) mean += flux[a + i];
        mean /= n;
        double var = 0;
        for (int i = 0; i < n; i++) var += (flux[a + i] - mean) * (flux[a + i] - mean);
        double std = Math.Sqrt(var / Math.Max(1, n - 1));
        if (std <= 0) return ([], onsets, []);
        for (int i = 0; i < n; i++) onsets[i] = (float)(flux[a + i] / std);

        // The period at every frame, between window centres.
        var period = new double[n];
        int k = 0;
        for (int i = 0; i < n; i++)
        {
            double t = a + i;
            while (k + 1 < ws.Count && ws[k + 1].Center <= t) k++;
            if (t <= ws[0].Center) period[i] = ws[0].Period;
            else if (k + 1 >= ws.Count) period[i] = ws[^1].Period;
            else
            {
                double f = (t - ws[k].Center) / (ws[k + 1].Center - ws[k].Center);
                period[i] = ws[k].Period + f * (ws[k + 1].Period - ws[k].Period);
            }
        }

        // The local score: the onsets smoothed by a Gaussian a thirty-second of a beat wide.
        double meanPeriod = period.Average();
        double sigma = Math.Max(1, meanPeriod / 32);
        int half = (int)Math.Ceiling(3 * sigma);
        var kernel = new double[2 * half + 1];
        for (int j = -half; j <= half; j++) kernel[j + half] = Math.Exp(-0.5 * (j / sigma) * (j / sigma));
        var local = new double[n];
        for (int i = 0; i < n; i++)
        {
            double s = 0;
            for (int j = -half; j <= half; j++)
            {
                int at = i + j;
                if ((uint)at < (uint)n) s += kernel[j + half] * onsets[at];
            }
            local[i] = s;
        }

        double maxLocal = local.Max();
        var cum = new double[n];
        var back = new int[n];
        bool first = true;
        for (int i = 0; i < n; i++)
        {
            double p = period[i];
            int lo = i - (int)Math.Round(2 * p);
            int hi = i - (int)Math.Round(p / 2);
            double best = double.NegativeInfinity;
            int arg = -1;
            for (int j = Math.Max(0, lo); j <= hi; j++)
            {
                double r = Math.Log((i - j) / p);
                double score = cum[j] - Tightness * r * r;
                if (score > best) { best = score; arg = j; }
            }
            if (arg < 0) { cum[i] = local[i]; back[i] = -1; }
            else { cum[i] = local[i] + best; back[i] = arg; }
            // Until the first onset, chains start afresh (the tracker does not drag beats through a quiet intro).
            if (first && local[i] < 0.01 * maxLocal) back[i] = -1;
            else first = false;
        }

        int end = Math.Max(0, n - (int)Math.Round(period[n - 1]));
        int last = end;
        for (int i = end; i < n; i++) if (cum[i] > cum[last]) last = i;
        var beats = new List<double>();
        for (int i = last; i >= 0; i = back[i]) beats.Add(i);
        beats.Reverse();

        // Each beat to the top of the onset beside it, between frames; a beat in a quiet stretch stays on the grid.
        var peaks = beats.Select(t => (double)onsets[(int)t]).OrderBy(v => v).ToList();
        double median = peaks.Count > 0 ? peaks[peaks.Count / 2] : 0;
        var refined = new List<double>(beats.Count);
        foreach (double t in beats)
        {
            int at = (int)t;
            int lo = Math.Max(1, at - 3), hi = Math.Min(n - 2, at + 3);
            int top = at;
            for (int i = lo; i <= hi; i++) if (onsets[i] > onsets[top]) top = i;
            double pos = t;
            if (onsets[top] >= 0.3 * median && top > 0 && top < n - 1)
            {
                double y0 = onsets[top - 1], y1 = onsets[top], y2 = onsets[top + 1];
                double den = y0 - 2 * y1 + y2;
                pos = top + (den < 0 ? Math.Clamp(0.5 * (y0 - y2) / den, -0.5, 0.5) : 0);
            }
            refined.Add(a + pos);
        }
        return (refined, onsets, beats.Select(t => period[(int)t]).ToList());
    }

    /// <summary>
    /// The tempo of the beats: from the mean interval, leaving out gaps and doubled beats (more than
    /// <paramref name="tolerance"/> off the median; 15 % for the drums, 5 % for the mix, whose bent intervals would pull the mean).
    /// </summary>
    private double BpmOf(List<double> beats, double tolerance)
    {
        var intervals = new List<double>();
        for (int i = 1; i < beats.Count; i++) intervals.Add(beats[i] - beats[i - 1]);
        var sorted = intervals.OrderBy(v => v).ToList();
        double median = sorted[sorted.Count / 2];
        var kept = intervals.Where(v => Math.Abs(v - median) <= tolerance * median).ToList();
        if (kept.Count == 0 || median <= 0) return 0;
        return 60 * _fps / kept.Average();
    }
}
