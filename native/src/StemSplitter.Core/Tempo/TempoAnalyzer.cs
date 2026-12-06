namespace StemSplitter.Core.Tempo;

/// <summary>
/// The onset envelope of one source over a whole track, one value per frame (<see cref="OnsetEnvelope"/>), filled in
/// as the audio is separated: <see cref="Known"/> says which frames are computed.
/// </summary>
public sealed class OnsetTrack
{
    /// <summary>An empty envelope of <paramref name="frames"/> frames.</summary>
    public OnsetTrack(int frames)
    {
        Flux = new float[frames];
        LowFlux = new float[frames];
        Level = new float[frames];
        Known = new bool[frames];
    }

    /// <summary>The spectral flux of each frame.</summary>
    public float[] Flux { get; }

    /// <summary>The flux below <see cref="OnsetEnvelope.LowHz"/>.</summary>
    public float[] LowFlux { get; }

    /// <summary>Each frame's RMS level.</summary>
    public float[] Level { get; }

    /// <summary>Which frames are computed.</summary>
    public bool[] Known { get; }

    /// <summary>The number of frames.</summary>
    public int Frames => Flux.Length;

    /// <summary>The whole envelope of mono source audio (tests and offline use).</summary>
    public static OnsetTrack Of(ReadOnlySpan<float> mono, int sampleRate)
    {
        var (flux, lowFlux, level, _) = OnsetEnvelope.Of(mono, sampleRate);
        var track = new OnsetTrack(flux.Length);
        flux.CopyTo(track.Flux, 0);
        lowFlux.CopyTo(track.LowFlux, 0);
        level.CopyTo(track.Level, 0);
        Array.Fill(track.Known, true);
        return track;
    }
}

/// <summary>
/// One track's grid from its envelopes: the drums first, and the mix without drums and vocals where the drums fail.
/// The drums' beats stand wherever they are trusted (<see cref="BeatGrid.Usable"/>) and the drums can be heard. Every
/// other stretch of three seconds or more (an intro or a break without drums, brushes too faint to follow, a track with
/// no drums at all) is tracked again in the mix, and takes the mix's beats only if they are trusted there, more so than
/// the drums', and in step with the drums' beats either side. A stretch is one source or the other, never both.
/// </summary>
/// <remarks>
/// The mix envelope is asked for only when such a stretch exists, so an ordinary song costs what it did before. Keeps
/// the trackers' caches between calls, so analysing again as more of the track arrives costs only the new audio and the
/// tracking pass. Not thread-safe: one instance per track, on one thread.
/// </remarks>
public sealed class TempoAnalyzer
{
    /// <summary>A stretch where the drums fail must be at least this long to be tracked in the mix.</summary>
    public const double MinWeakSeconds = 3;

    /// <summary>The mix is analysed this far either side of a weak stretch, so its windows see the music around it.</summary>
    public const double MarginSeconds = 4;

    /// <summary>The drums are silent where their level stays this far (dB) under their loud passages for a second.</summary>
    public const double QuietDb = -30;

    /// <summary>A mix stretch whose first or last beat is further than this (of a beat) from the drums' grid is out of step.</summary>
    public const double PhaseTolerance = 0.2;

    private readonly OnsetFraming _framing;
    private readonly int _frames;
    private readonly BeatTracker _drums;
    private readonly BeatTracker _mix;
    private (bool[] Known, double Hint, TempoEstimate Estimate)? _lastMix;

    /// <summary>An analyzer for the envelopes (<paramref name="frames"/> frames in <paramref name="framing"/>) of one track.</summary>
    public TempoAnalyzer(OnsetFraming framing, int frames)
    {
        _framing = framing;
        _frames = frames;
        _drums = new BeatTracker(framing.FrameRate, BeatSource.Drums);
        _mix = new BeatTracker(framing.FrameRate, BeatSource.Mix);
    }

    /// <summary>
    /// The grid of the track so far. <paramref name="drums"/> is the drums' envelope, or null when the track has no
    /// drums stem. <paramref name="mix"/> is called only when the drums fail somewhere: it brings the mix's envelope up to
    /// date over the frames its argument marks (as far as they are separated) and returns it, or null when the track has
    /// no stems for a mix.
    /// </summary>
    public BeatGrid Analyze(OnsetTrack? drums, Func<bool[], OnsetTrack?> mix)
    {
        int frames = _frames;
        if (drums is not null && drums.Frames != frames) throw new ArgumentException("the drums' envelope is not this track's", nameof(drums));
        var d = drums is null ? TempoEstimate.None : _drums.Analyze(drums.Flux, drums.LowFlux, drums.Level, drums.Known);
        var drumGrid = BeatGrid.From(d, _framing, BeatSource.Drums);

        bool[] need;
        bool[] quiet = [];
        List<(int A, int B)> runs;
        if (drums is null)
        {
            need = new bool[frames];
            Array.Fill(need, true);
            runs = [];
        }
        else
        {
            quiet = Quiet(drums);
            runs = WeakRuns(drums, d, quiet);
            if (runs.Count == 0) return drumGrid;
            need = new bool[frames];
            // On a grid of whole margins, so a stretch whose edge moves by a frame as the drums are tracked again asks
            // for the same frames, and the mix's last estimate can be used again.
            int margin = (int)Math.Round(MarginSeconds * _framing.FrameRate);
            foreach (var (a, b) in runs)
            {
                int lo = Math.Max(0, (a - margin) / margin * margin), hi = Math.Min(frames, ((b + margin) / margin + 1) * margin);
                for (int t = lo; t < hi; t++) need[t] = drums.Known[t];
            }
        }

        var m = mix(need);
        if (m is null) return drumGrid;
        if (drums is null)
        {
            // No drums at all: the mix is the grid, as far as it is separated.
            return BeatGrid.From(MixEstimate(m, m.Known, 0), _framing, BeatSource.Mix);
        }

        var known = new bool[frames];
        for (int t = 0; t < frames; t++) known[t] = need[t] && m.Known[t];
        // The drums' tempo, to half a bpm: it only picks the mix's peak (within 4 %), and a hint that moves by a hundredth
        // as the drums are tracked again would defeat the reuse of the mix's estimate.
        double hint = drumGrid.IsUsable ? Math.Round(d.Bpm * 2) / 2 : 0;
        var e = MixEstimate(m, known, hint);
        return Combine(d, e, runs, quiet);
    }

    /// <summary>
    /// The mix's estimate over <paramref name="known"/>: the last one again when neither those frames nor the hint have
    /// changed since (most new chunks extend the drums' good stretches and leave the weak ones as they were).
    /// </summary>
    private TempoEstimate MixEstimate(OnsetTrack m, bool[] known, double hint)
    {
        if (_lastMix is { } last && last.Hint == hint && last.Known.AsSpan().SequenceEqual(known)) return last.Estimate;
        var estimate = _mix.Analyze(m.Flux, m.LowFlux, m.Level, known, hint);
        _lastMix = ((bool[])known.Clone(), hint, estimate);
        return estimate;
    }

    /// <summary>
    /// Stretches (frames) where the drums' envelope is known but their beats are not to be trusted: away from any beat,
    /// between beats under <see cref="BeatGrid.Usable"/>, or where the drums are silent. Shorter than
    /// <see cref="MinWeakSeconds"/>, a stretch is left to the drums.
    /// </summary>
    private List<(int A, int B)> WeakRuns(OnsetTrack drums, TempoEstimate d, bool[] quiet)
    {
        int frames = drums.Frames;
        var strong = new bool[frames];
        bool usable = d.Confidence >= BeatGrid.Usable || d.Strength.Any(s => s >= BeatGrid.Usable);
        if (usable)
        {
            var beats = d.Beats;
            for (int i = 0; i + 1 < beats.Count; i++)
            {
                if (d.Strength[i] < BeatGrid.Usable || d.Strength[i + 1] < BeatGrid.Usable) continue;
                double gap = beats[i + 1] - beats[i];
                double period = LocalPeriod(beats, i);
                if (gap > 1.5 * period) continue; // a gap between analysed stretches
                for (int t = Math.Max(0, (int)Math.Floor(beats[i])); t < Math.Min(frames, (int)Math.Ceiling(beats[i + 1])); t++) strong[t] = true;
            }
        }

        var runs = new List<(int, int)>();
        int min = (int)Math.Ceiling(MinWeakSeconds * _framing.FrameRate);
        int x = 0;
        while (x < frames)
        {
            if (!drums.Known[x] || (strong[x] && !quiet[x])) { x++; continue; }
            int a = x;
            while (x < frames && drums.Known[x] && (!strong[x] || quiet[x])) x++;
            if (x - a >= min) runs.Add((a, x));
        }
        return runs;
    }

    /// <summary>
    /// Frames where the drums are silent: their loudest frame within half a second either side is <see cref="QuietDb"/>
    /// under the level of their loud passages (the 90th percentile), or under the tracker's silence level.
    /// </summary>
    private bool[] Quiet(OnsetTrack drums)
    {
        int frames = drums.Frames;
        var levels = new List<float>();
        for (int t = 0; t < frames; t++) if (drums.Known[t]) levels.Add(drums.Level[t]);
        var quiet = new bool[frames];
        if (levels.Count == 0) return quiet;
        levels.Sort();
        double loud = levels[(int)(0.9 * (levels.Count - 1))];
        double floor = Math.Max(loud * Math.Pow(10, QuietDb / 20), 0.3 * BeatTracker.SilenceRms);
        int half = (int)Math.Round(0.5 * _framing.FrameRate);

        // A running maximum over the window: a monotonic queue of frame indices, in an array.
        var queue = new int[frames];
        int head = 0, tail = 0, next = 0;
        float Value(int t) => drums.Known[t] ? drums.Level[t] : 0;
        for (int t = 0; t < frames; t++)
        {
            for (; next < frames && next <= t + half; next++)
            {
                float v = Value(next);
                while (tail > head && Value(queue[tail - 1]) <= v) tail--;
                queue[tail++] = next;
            }
            while (queue[head] < t - half) head++;
            quiet[t] = Value(queue[head]) < floor;
        }
        return quiet;
    }

    /// <summary>
    /// The drums' beats where they are trusted, and the mix's in each weak stretch where the mix is trusted, more so
    /// than the drums, and in step with the drums' beats either side.
    /// </summary>
    private BeatGrid Combine(TempoEstimate d, TempoEstimate e, List<(int A, int B)> runs, bool[] quiet)
    {
        var useMix = new bool[runs.Count];
        bool any = false;
        for (int r = 0; r < runs.Count; r++)
        {
            var (a, b) = runs[r];
            var mixIdx = Indices(e.Beats, a, b);
            if (mixIdx.Count < 2) continue;
            double sMix = mixIdx.Average(i => e.Strength[i]);
            var drumIdx = Indices(d.Beats, a, b);
            double sDrums = drumIdx.Count == 0 ? 0 : drumIdx.Average(i => quiet[Math.Clamp((int)d.Beats[i], 0, quiet.Length - 1)] ? 0 : d.Strength[i]);
            if (sMix < BeatGrid.Usable || sMix <= sDrums) continue;
            if (!InStep(d, e.Beats[mixIdx[0]], e.Beats[mixIdx[^1]], a, b)) continue;
            useMix[r] = true;
            any = true;
        }
        if (!any) return BeatGrid.From(d, _framing, BeatSource.Drums);

        // Merge: the drums' beats outside the stretches the mix takes, the mix's inside them.
        var merged = new List<(double Beat, double Strength, bool Mix)>();
        for (int i = 0; i < d.Beats.Count; i++)
            if (RunOf(d.Beats[i], runs, useMix) < 0) merged.Add((d.Beats[i], d.Strength[i], false));
        for (int i = 0; i < e.Beats.Count; i++)
            if (RunOf(e.Beats[i], runs, useMix) >= 0) merged.Add((e.Beats[i], e.Strength[i], true));
        merged.Sort((x, y) => x.Beat.CompareTo(y.Beat));

        // Where a stretch meets the drums, a mix beat too close to a drums beat is the same beat twice: keep the drums'.
        var result = new List<(double Beat, double Strength, bool Mix)>(merged.Count);
        foreach (var beat in merged)
        {
            if (result.Count > 0)
            {
                var prev = result[^1];
                double period = 60 * _framing.FrameRate / (beat.Mix ? Math.Max(e.Bpm, 1) : Math.Max(d.Bpm, 1));
                if (beat.Beat - prev.Beat < 0.5 * period && prev.Mix != beat.Mix)
                {
                    if (prev.Mix) result[^1] = beat;
                    continue;
                }
            }
            result.Add(beat);
        }

        int fromMix = result.Count(x => x.Mix);
        bool mostlyMix = fromMix * 2 > result.Count;
        var main = mostlyMix ? e : d;
        var combined = new TempoEstimate(main.Bpm, main.Confidence, result.Select(x => x.Beat).ToArray(), result.Select(x => x.Strength).ToArray());
        return BeatGrid.From(combined, _framing, mostlyMix ? BeatSource.Mix : BeatSource.Drums);
    }

    /// <summary>
    /// True when the mix's beats in stretch <paramref name="a"/> to <paramref name="b"/> land on the drums' grid carried
    /// on from the trusted drums beats just outside it (either side, where there are any): within
    /// <see cref="PhaseTolerance"/> of a beat. Bass on the off-beats would otherwise move the grid by half a beat.
    /// </summary>
    private static bool InStep(TempoEstimate d, double firstMix, double lastMix, int a, int b)
    {
        if (d.Beats.Count < 2) return true;
        int before = -1, after = -1;
        for (int i = 0; i < d.Beats.Count; i++)
        {
            if (d.Beats[i] < a && d.Strength[i] >= BeatGrid.Usable) before = i;
            if (d.Beats[i] >= b && d.Strength[i] >= BeatGrid.Usable) { after = i; break; }
        }
        if (before >= 0 && !OnGrid(d.Beats[before], LocalPeriod(d.Beats, before), firstMix)) return false;
        if (after >= 0 && !OnGrid(d.Beats[after], LocalPeriod(d.Beats, after), lastMix)) return false;
        return true;

        static bool OnGrid(double anchor, double period, double beat)
        {
            double k = (beat - anchor) / period;
            if (Math.Abs(k) > 8) return true; // too far to carry the drums' grid without drift: nothing to check
            return Math.Abs(k - Math.Round(k)) <= PhaseTolerance;
        }
    }

    private static List<int> Indices(IReadOnlyList<double> beats, int a, int b)
    {
        var list = new List<int>();
        for (int i = 0; i < beats.Count; i++) if (beats[i] >= a && beats[i] < b) list.Add(i);
        return list;
    }

    private static int RunOf(double beat, List<(int A, int B)> runs, bool[] useMix)
    {
        for (int r = 0; r < runs.Count; r++) if (useMix[r] && beat >= runs[r].A && beat < runs[r].B) return r;
        return -1;
    }

    /// <summary>The median of up to four intervals either side of beat <paramref name="i"/>.</summary>
    private static double LocalPeriod(IReadOnlyList<double> beats, int i)
    {
        var intervals = new List<double>();
        for (int j = Math.Max(1, i - 3); j <= Math.Min(beats.Count - 1, i + 4); j++) intervals.Add(beats[j] - beats[j - 1]);
        if (intervals.Count == 0) return 1;
        intervals.Sort();
        return intervals[intervals.Count / 2];
    }
}
