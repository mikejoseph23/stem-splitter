using StemSplitter.Core.Player;

namespace StemSplitter.Core.Tempo;

/// <summary>A stretch of a track in source samples, <see cref="From"/> to <see cref="To"/>.</summary>
public readonly record struct SampleSpan(double From, double To)
{
    /// <summary>True when <paramref name="sample"/> is inside the span (ends included).</summary>
    public bool Contains(double sample) => sample >= From && sample <= To;
}

/// <summary>
/// The grid in effect for one track: the detected grid (<see cref="BeatGrid"/>) with the user's correction
/// (<see cref="TrackTempo"/>) applied, and the bars counted on it. Beats are in source samples, ascending. Built by
/// <see cref="Build"/>; immutable, so a reader can hold one while the player builds the next.
/// </summary>
/// <remarks>
/// <para><b>Stretches.</b> Detected beats are only where the track has been separated and analysed; a beat further than
/// <see cref="GapRatio"/> local beats from the one before starts a new stretch. Half and double never reach across a gap.</para>
/// <para><b>Bars</b> are counted, not detected. With no bar start, each stretch's first beat starts a bar (a manual grid's
/// anchor does). With a bar start, bars are counted from that beat by beat count on both sides; across a gap the count
/// carries on by the number of beats that fit in it.</para>
/// <para><b>Trust.</b> <see cref="Usable"/> lists where the grid can be drawn and snapped to: a manual grid everywhere, a
/// detected one where its beats are trusted (<see cref="BeatGrid.Usable"/>, averaged over a few neighbours).</para>
/// </remarks>
public sealed class TempoGrid
{
    /// <summary>An interval this many times the local beat (the median of its neighbours) is a gap between stretches.</summary>
    public const double GapRatio = 1.6;

    /// <summary>Intervals or beats either side that make a beat's neighbourhood.</summary>
    private const int Neighbours = 4;

    private readonly double[] _beats;
    private readonly double[] _strength;
    private readonly int[] _beatInBar;
    private readonly int[] _bars;
    private readonly SampleSpan[] _usable;
    private readonly BeatGrid? _detected;

    private TempoGrid(int sampleRate, double bpm, double confidence, bool corrected, bool manual, BeatSource? detectedFrom, int beatsPerBar,
        double nudgeMs, double[] beats, double[] strength, int[] beatInBar, int barStartIndex, SampleSpan[] usable, BeatGrid? detected)
    {
        SampleRate = sampleRate;
        Bpm = bpm;
        Confidence = confidence;
        Corrected = corrected;
        Manual = manual;
        DetectedFrom = detectedFrom;
        BeatsPerBar = beatsPerBar;
        NudgeMs = nudgeMs;
        _beats = beats;
        _strength = strength;
        _beatInBar = beatInBar;
        BarStartIndex = barStartIndex;
        _usable = usable;
        _detected = detected;
        var bars = new List<int>();
        for (int i = 0; i < beatInBar.Length; i++) if (beatInBar[i] == 0) bars.Add(i);
        _bars = bars.ToArray();
    }

    /// <summary>No grid: no track, or nothing detected and nothing set.</summary>
    public static TempoGrid None(int sampleRate) =>
        new(sampleRate, 0, 0, false, false, null, TrackTempo.DefaultBeatsPerBar, 0, [], [], [], -1, [], null);

    /// <summary>The track's sample rate.</summary>
    public int SampleRate { get; }

    /// <summary>The tempo in effect (beats per minute, after the factor), or 0 when there is none.</summary>
    public double Bpm { get; }

    /// <summary>How sure the grid is, 0 to 1: the detection's, or 1 for a manual tempo.</summary>
    public double Confidence { get; }

    /// <summary>True when the user corrected anything (<see cref="TrackTempo.IsCorrected"/>).</summary>
    public bool Corrected { get; }

    /// <summary>True when the tempo is tapped or typed rather than detected.</summary>
    public bool Manual { get; }

    /// <summary>Where the detected grid's beats came from, or null when nothing usable was detected.</summary>
    public BeatSource? DetectedFrom { get; }

    /// <summary>Beats in a bar.</summary>
    public int BeatsPerBar { get; }

    /// <summary>The nudge applied, in milliseconds (the correction's, limited to half a beat).</summary>
    public double NudgeMs { get; }

    /// <summary>Beat positions in source samples, ascending.</summary>
    public IReadOnlyList<double> Beats => _beats;

    /// <summary>How sure each beat is, 0 to 1, one per beat (1 on a manual grid).</summary>
    public IReadOnlyList<double> Strength => _strength;

    /// <summary>The beats (indices into <see cref="Beats"/>) where bars start, ascending.</summary>
    public IReadOnlyList<int> Bars => _bars;

    /// <summary>The beat (an index into <see cref="Beats"/>) where bar 1 is: the bar start the user set, else the anchor of a manual grid, else the first beat; -1 with no beats.</summary>
    public int BarStartIndex { get; }

    /// <summary>Where the grid is trusted: drawn on the waveform and snapped to. Ascending, not overlapping.</summary>
    public IReadOnlyList<SampleSpan> Usable => _usable;

    /// <summary>True when there is a tempo to use (a manual one, or a detection that is usable), whether or not there are beats to place.</summary>
    public bool HasTempo => Bpm > 0 && (Manual || DetectedFrom is not null);

    // ------------------------------------------------------------------------------------------ queries

    /// <summary>The last beat at or before <paramref name="sample"/>, or -1.</summary>
    public int BeatAtOrBefore(double sample) => UpperBound(_beats, sample) - 1;

    /// <summary>The beat nearest <paramref name="sample"/>, or -1 when there are none.</summary>
    public int NearestBeat(double sample)
    {
        if (_beats.Length == 0) return -1;
        int i = UpperBound(_beats, sample);
        if (i == 0) return 0;
        if (i == _beats.Length) return i - 1;
        return sample - _beats[i - 1] <= _beats[i] - sample ? i - 1 : i;
    }

    /// <summary>The beat that starts the bar nearest <paramref name="sample"/>, or -1 when there are no bars.</summary>
    public int NearestBar(double sample)
    {
        if (_bars.Length == 0) return -1;
        int lo = 0, hi = _bars.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (_beats[_bars[mid]] <= sample) lo = mid + 1;
            else hi = mid;
        }
        if (lo == 0) return _bars[0];
        if (lo == _bars.Length) return _bars[^1];
        return sample - _beats[_bars[lo - 1]] <= _beats[_bars[lo]] - sample ? _bars[lo - 1] : _bars[lo];
    }

    /// <summary>The bar <paramref name="sample"/> is in, as an index into <see cref="Bars"/>; -1 before the first bar or with none.</summary>
    public int BarIndexAt(double sample)
    {
        int lo = 0, hi = _bars.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (_beats[_bars[mid]] <= sample) lo = mid + 1;
            else hi = mid;
        }
        return lo - 1;
    }

    /// <summary>True when beat <paramref name="beat"/> (an index into <see cref="Beats"/>) starts a bar.</summary>
    public bool IsBarStart(int beat) => (uint)beat < (uint)_beatInBar.Length && _beatInBar[beat] == 0;

    /// <summary>Where beat <paramref name="beat"/> falls in its bar, 0 (the bar's first) to <see cref="BeatsPerBar"/> - 1.</summary>
    public int BeatInBar(int beat) => _beatInBar[beat];

    /// <summary>True when <paramref name="sample"/> is where the grid is trusted.</summary>
    public bool IsTrustedAt(double sample)
    {
        foreach (var span in _usable) if (span.Contains(sample)) return true;
        return false;
    }

    /// <summary>
    /// This grid as a <see cref="BeatGrid"/> for the count-in (<see cref="CountInMath.Plan"/>): the detected grid itself
    /// when nothing is corrected, else the beats in effect. Null when there are fewer than two beats.
    /// </summary>
    public BeatGrid? AsBeatGrid()
    {
        if (!Corrected) return _detected;
        if (_beats.Length < 2) return null;
        return new BeatGrid(Bpm, Confidence, _beats, _strength, SampleRate, DetectedFrom ?? BeatSource.Drums);
    }

    /// <summary>True when <paramref name="other"/> has the same beats, bars and trusted spans (a client need not ask again).</summary>
    public bool SameAs(TempoGrid? other) =>
        other is not null && other.BeatsPerBar == BeatsPerBar && other._beats.AsSpan().SequenceEqual(_beats)
        && other._beatInBar.AsSpan().SequenceEqual(_beatInBar) && other._usable.AsSpan().SequenceEqual(_usable);

    // ------------------------------------------------------------------------------------------- build

    /// <summary>
    /// A grid put back together from what <c>tempo.grid</c> reports (beats, bar starts and trusted spans, here in source
    /// samples), so a client can apply the same snap rules (<see cref="BeatSnap"/>) the player applies, for example to
    /// show a loop edge where it will land while it is dragged. Nothing is worked out again: the bars and spans are taken
    /// as given. Every beat is as sure as the grid (<paramref name="confidence"/>).
    /// </summary>
    public static TempoGrid FromParts(int sampleRate, double bpm, double confidence, int beatsPerBar, IReadOnlyList<double> beats,
        IReadOnlyList<int> bars, int barStartIndex, IReadOnlyList<SampleSpan> usable)
    {
        int bpb = TrackTempo.IsValidBeatsPerBar(beatsPerBar) ? beatsPerBar : TrackTempo.DefaultBeatsPerBar;
        var b = beats.ToArray();
        var isBar = new bool[b.Length];
        foreach (int i in bars) if ((uint)i < (uint)b.Length) isBar[i] = true;
        var inBar = new int[b.Length];
        int last = -1;
        for (int i = 0; i < b.Length; i++)
        {
            if (isBar[i]) { last = i; continue; }
            int k = last >= 0 ? (int)Mod(i - last, bpb) : (int)Mod(i - (bars.Count > 0 ? bars[0] : 0), bpb);
            inBar[i] = k == 0 ? 1 : k; // only the bar starts given are bar starts
        }
        return new TempoGrid(sampleRate > 0 ? sampleRate : 44100, bpm, confidence, false, false, BeatSource.Drums, bpb, 0, b, Fill(b.Length, confidence),
            inBar, barStartIndex, usable.ToArray(), null);
    }

    /// <summary>
    /// The grid in effect: <paramref name="correction"/> applied to <paramref name="detected"/> (null when nothing is
    /// detected yet) for a track of <paramref name="numSamples"/> samples (0 when unknown) at <paramref name="sampleRate"/>.
    /// In order: the base beats (a steady grid from a manual tempo with an anchor, else the detected beats), the factor,
    /// the nudge, then the bars.
    /// </summary>
    public static TempoGrid Build(BeatGrid? detected, TrackTempo correction, long numSamples, int sampleRate)
    {
        int sr = sampleRate > 0 ? sampleRate : detected?.SampleRate ?? 44100;
        var t = correction;
        int bpb = TrackTempo.IsValidBeatsPerBar(t.BeatsPerBar) ? t.BeatsPerBar : TrackTempo.DefaultBeatsPerBar;
        double factor = TrackTempo.IsValidFactor(t.Factor) ? t.Factor : 1;
        bool corrected = t.IsCorrected;
        BeatSource? from = detected is { IsUsable: true } ? detected.Source : null;
        bool manual = t.Bpm is { } mb && CountInMath.IsValidBpm(mb);

        double baseBpm = manual ? t.Bpm!.Value : detected?.Bpm ?? 0;
        double bpm = baseBpm * factor;
        double confidence = manual ? 1 : detected?.Confidence ?? 0;
        double period = bpm > 0 ? 60.0 * sr / bpm : 0;
        double nudgeMs = corrected ? TrackTempo.ClampNudge(t.NudgeMs, period, sr) : 0;
        double nudge = nudgeMs * sr / 1000.0;
        double? barStart = t.BarStartSeconds is { } bs && double.IsFinite(bs) ? bs * sr : null;

        double[] beats;
        double[] strength;
        long[] numbers;
        bool[] stretchStart;
        double? barRef; // where bar 1 is, in the beats after the nudge, or null: each stretch's first beat
        bool trustAll;

        if (manual && t.AnchorSeconds is { } anchorSeconds && double.IsFinite(anchorSeconds))
        {
            // A steady grid across the whole track. Half keeps the beats in step with the bar start (else the anchor).
            double basePeriod = 60.0 * sr / baseBpm;
            double anchor = anchorSeconds * sr;
            if (factor == 0.5 && barStart is { } b) anchor += Math.Round((b - nudge - anchor) / basePeriod) * basePeriod;
            double first = anchor - Math.Floor((anchor + nudge) / period) * period; // the earliest beat at or after 0 once nudged
            double limit = numSamples > 0 ? numSamples : anchor + period;
            var list = new List<double>();
            for (long k = 0; ; k++)
            {
                double beat = first + k * period + nudge;
                if (beat >= limit) break;
                if (beat >= 0) list.Add(beat);
            }
            beats = list.ToArray();
            strength = Fill(beats.Length, 1);
            numbers = new long[beats.Length];
            for (int i = 0; i < numbers.Length; i++) numbers[i] = i;
            stretchStart = new bool[beats.Length];
            if (beats.Length > 0) stretchStart[0] = true;
            barRef = barStart ?? anchor + nudge;
            trustAll = true;
        }
        else if (!manual && detected is { Beats.Count: > 0 } d)
        {
            beats = d.Beats.ToArray();
            strength = d.Strength.Count == beats.Length ? d.Strength.ToArray() : Fill(beats.Length, d.Confidence);
            (numbers, stretchStart) = Number(beats);
            if (factor == 2) (beats, strength, numbers, stretchStart) = Double(beats, strength, numbers, stretchStart);
            else if (factor == 0.5)
            {
                int? keep = barStart is { } b ? NearestIndex(beats, b - nudge) : null;
                (beats, strength, numbers, stretchStart) = Halve(beats, strength, numbers, stretchStart, keep);
            }
            if (nudge != 0)
            {
                for (int i = 0; i < beats.Length; i++) beats[i] += nudge;
                (beats, strength, numbers, stretchStart) = Clip(beats, strength, numbers, stretchStart, numSamples);
            }
            barRef = barStart;
            trustAll = false;
        }
        else
        {
            // Nothing to place: no detection yet, or a manual tempo without a phase (it sets only the count-in's speed).
            beats = [];
            strength = [];
            numbers = [];
            stretchStart = [];
            barRef = null;
            trustAll = manual;
        }

        // Bars.
        int k0 = barRef is { } r ? NearestIndex(beats, r) : -1;
        var inBar = new int[beats.Length];
        long origin = 0;
        for (int i = 0; i < beats.Length; i++)
        {
            if (k0 < 0 && stretchStart[i]) origin = numbers[i];
            inBar[i] = (int)Mod(numbers[i] - (k0 >= 0 ? numbers[k0] : origin), bpb);
        }
        int barStartIndex = k0 >= 0 ? k0 : beats.Length > 0 ? 0 : -1;

        // Trust.
        SampleSpan[] usable;
        double end = numSamples > 0 ? numSamples : double.PositiveInfinity;
        if (trustAll && beats.Length > 0) usable = [new SampleSpan(Math.Max(0, beats[0] - period / 2), Math.Min(end, beats[^1] + period / 2))];
        else if (!trustAll && detected is { IsUsable: true }) usable = TrustedSpans(beats, strength, stretchStart, end);
        else usable = [];

        return new TempoGrid(sr, Math.Round(bpm, 2), confidence, corrected, manual, from, bpb, nudgeMs, beats, strength, inBar, barStartIndex, usable,
            corrected ? null : detected);
    }

    /// <summary>
    /// Numbers the beats: consecutive within a stretch, and across a gap by how many local beats fit in it. Also marks
    /// where each stretch starts.
    /// </summary>
    private static (long[] Numbers, bool[] StretchStart) Number(double[] beats)
    {
        int n = beats.Length;
        var numbers = new long[n];
        var start = new bool[n];
        if (n == 0) return (numbers, start);
        start[0] = true;
        var intervals = new double[n];
        for (int i = 1; i < n; i++) intervals[i] = beats[i] - beats[i - 1];
        var near = new List<double>(2 * Neighbours);
        for (int i = 1; i < n; i++)
        {
            near.Clear();
            for (int j = Math.Max(1, i - Neighbours); j <= Math.Min(n - 1, i + Neighbours); j++) if (j != i) near.Add(intervals[j]);
            double local = near.Count > 0 ? Median(near) : intervals[i];
            if (local <= 0 || intervals[i] <= GapRatio * local) numbers[i] = numbers[i - 1] + 1;
            else
            {
                numbers[i] = numbers[i - 1] + Math.Max(1, (long)Math.Round(intervals[i] / local));
                start[i] = true;
            }
        }
        return (numbers, start);
    }

    /// <summary>Factor 2: a beat midway between each pair inside a stretch, as sure as the less sure of the two.</summary>
    private static (double[], double[], long[], bool[]) Double(double[] beats, double[] strength, long[] numbers, bool[] start)
    {
        var b = new List<double>(beats.Length * 2);
        var s = new List<double>(beats.Length * 2);
        var n = new List<long>(beats.Length * 2);
        var st = new List<bool>(beats.Length * 2);
        for (int i = 0; i < beats.Length; i++)
        {
            if (i > 0 && !start[i])
            {
                b.Add((beats[i - 1] + beats[i]) / 2);
                s.Add(Math.Min(strength[i - 1], strength[i]));
                n.Add(2 * numbers[i - 1] + 1);
                st.Add(false);
            }
            b.Add(beats[i]);
            s.Add(strength[i]);
            n.Add(2 * numbers[i]);
            st.Add(start[i]);
        }
        return (b.ToArray(), s.ToArray(), n.ToArray(), st.ToArray());
    }

    /// <summary>
    /// Factor 0.5: every other beat. The half kept is the one with the bar start's beat (<paramref name="keep"/>) in it, or,
    /// with no bar start, the one with each stretch's first beat.
    /// </summary>
    private static (double[], double[], long[], bool[]) Halve(double[] beats, double[] strength, long[] numbers, bool[] start, int? keep)
    {
        var b = new List<double>(beats.Length / 2 + 1);
        var s = new List<double>(beats.Length / 2 + 1);
        var n = new List<long>(beats.Length / 2 + 1);
        var st = new List<bool>(beats.Length / 2 + 1);
        long reference = keep is { } k ? numbers[k] : 0;
        bool pendingStart = false;
        for (int i = 0; i < beats.Length; i++)
        {
            if (start[i])
            {
                pendingStart = true;
                if (keep is null) reference = numbers[i];
            }
            if (Mod(numbers[i] - reference, 2) != 0) continue;
            b.Add(beats[i]);
            s.Add(strength[i]);
            n.Add((numbers[i] - Mod(reference, 2)) / 2);
            st.Add(pendingStart);
            pendingStart = false;
        }
        return (b.ToArray(), s.ToArray(), n.ToArray(), st.ToArray());
    }

    /// <summary>Drops beats a nudge moved before the track's start or past its end; a stretch whose first beat went starts at its next.</summary>
    private static (double[], double[], long[], bool[]) Clip(double[] beats, double[] strength, long[] numbers, bool[] start, long numSamples)
    {
        double end = numSamples > 0 ? numSamples : double.PositiveInfinity;
        int lo = 0, hi = beats.Length;
        while (lo < hi && beats[lo] < 0) lo++;
        while (hi > lo && beats[hi - 1] >= end) hi--;
        if (lo == 0 && hi == beats.Length) return (beats, strength, numbers, start);
        var st = start[lo..hi];
        if (st.Length > 0) st[0] = true;
        return (beats[lo..hi], strength[lo..hi], numbers[lo..hi], st);
    }

    /// <summary>Runs of beats whose neighbourhood (within the stretch) is trusted on average, each widened by half a beat either side.</summary>
    private static SampleSpan[] TrustedSpans(double[] beats, double[] strength, bool[] start, double end)
    {
        int n = beats.Length;
        var trusted = new bool[n];
        int stretch = 0;
        for (int i = 0; i < n; i++)
        {
            if (start[i]) stretch = i;
            int stretchEnd = i + 1;
            while (stretchEnd < n && !start[stretchEnd]) stretchEnd++;
            int lo = Math.Max(stretch, i - Neighbours), hi = Math.Min(stretchEnd - 1, i + Neighbours);
            double sum = 0;
            for (int j = lo; j <= hi; j++) sum += strength[j];
            trusted[i] = sum / (hi - lo + 1) >= BeatGrid.Usable;
        }
        var spans = new List<SampleSpan>();
        int a = -1;
        for (int i = 0; i <= n; i++)
        {
            bool on = i < n && trusted[i] && !(a >= 0 && start[i]);
            if (on && a < 0) { a = i; continue; }
            if (on) continue;
            if (a >= 0 && i - 1 > a)
            {
                double half = (beats[i - 1] - beats[a]) / (i - 1 - a) / 2;
                spans.Add(new SampleSpan(Math.Max(0, beats[a] - half), Math.Min(end, beats[i - 1] + half)));
            }
            a = i < n && trusted[i] ? i : -1; // a trusted beat that starts a new stretch starts a new run
        }
        return spans.ToArray();
    }

    private static int NearestIndex(double[] beats, double sample)
    {
        if (beats.Length == 0) return -1;
        int i = UpperBound(beats, sample);
        if (i == 0) return 0;
        if (i == beats.Length) return i - 1;
        return sample - beats[i - 1] <= beats[i] - sample ? i - 1 : i;
    }

    /// <summary>The first index whose value is greater than <paramref name="value"/>.</summary>
    private static int UpperBound(double[] values, double value)
    {
        int lo = 0, hi = values.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (values[mid] <= value) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    private static double Median(List<double> values)
    {
        values.Sort();
        int m = values.Count / 2;
        return values.Count % 2 == 1 ? values[m] : (values[m - 1] + values[m]) / 2;
    }

    private static long Mod(long value, long m) => ((value % m) + m) % m;

    private static double[] Fill(int n, double value)
    {
        var a = new double[n];
        Array.Fill(a, value);
        return a;
    }
}
