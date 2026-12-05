namespace StemSplitter.Core.Tempo;

/// <summary>
/// A track's detected beat grid, in source samples: the beats the tracker found in the separated drums, their average
/// tempo, and how sure it is. Beats are only where the drums have been separated and analysed; between analysed
/// stretches there are none. Immutable.
/// </summary>
/// <param name="Bpm">The average tempo of the beats (beats per minute).</param>
/// <param name="Confidence">0 to 1; the count-in uses the grid at <see cref="Usable"/> or above.</param>
/// <param name="Beats">Beat positions in source samples (fractional), ascending.</param>
/// <param name="Strength">The confidence where each beat is (0 to 1), one per beat.</param>
/// <param name="SampleRate">The track's sample rate.</param>
public sealed record BeatGrid(double Bpm, double Confidence, IReadOnlyList<double> Beats, IReadOnlyList<double> Strength, int SampleRate)
{
    /// <summary>No grid: nothing detected.</summary>
    public static BeatGrid None(int sampleRate) => new(0, 0, [], [], sampleRate);

    /// <summary>The confidence from which the count-in trusts the grid; below it, play has a pre-roll instead of clicks.</summary>
    public const double Usable = 0.35;

    /// <summary>
    /// Source samples from the frame position the tracker reports to the start of the hit, measured on synthetic drums:
    /// the flux of a frame peaks a little before its window is centred on the attack.
    /// </summary>
    public const double PhaseOffsetSeconds = 0.0015;

    /// <summary>True when the count-in should use this grid.</summary>
    public bool IsUsable => Confidence >= Usable && Bpm > 0 && Beats.Count >= 2;

    /// <summary>Converts the tracker's frames into a grid in source samples.</summary>
    public static BeatGrid From(TempoEstimate estimate, OnsetFraming framing)
    {
        double offset = PhaseOffsetSeconds * framing.SampleRate;
        var beats = estimate.Beats.Select(t => framing.SampleAt(t) + offset).ToArray();
        return new BeatGrid(Math.Round(estimate.Bpm, 2), estimate.Confidence, beats, estimate.Strength, framing.SampleRate);
    }

    /// <summary>Detects the grid of a whole mono signal at once (tests and offline use).</summary>
    public static BeatGrid Detect(ReadOnlySpan<float> mono, int sampleRate)
    {
        var (flux, lowFlux, level, framing) = OnsetEnvelope.Of(mono, sampleRate);
        var known = new bool[flux.Length];
        Array.Fill(known, true);
        var estimate = new BeatTracker(framing.FrameRate).Analyze(flux, lowFlux, level, known);
        return From(estimate, framing);
    }

    /// <summary>
    /// The beat at or just after <paramref name="pos"/> (from <paramref name="tolerance"/> samples before it), the local
    /// beat period there (the mean of the neighbouring intervals) and the confidence there (the mean of the neighbouring
    /// beats'). Just past the last analysed beat (within two beats) the grid is carried on at the last period. False
    /// where nothing near was analysed.
    /// </summary>
    public bool TryBeatNear(long pos, double tolerance, out double beat, out double period, out double confidence)
    {
        beat = 0;
        period = 0;
        confidence = 0;
        if (Beats.Count < 2) return false;
        double from = pos - tolerance;
        int i = LowerBound(from);

        int pivot = Math.Clamp(i, 1, Beats.Count - 1);
        period = LocalPeriod(pivot);
        if (period <= 0) return false;
        confidence = LocalStrength(Math.Min(i, Beats.Count - 1));

        if (i >= Beats.Count)
        {
            double last = Beats[^1];
            if (from - last > 2 * period) return false;
            double k = Math.Ceiling((from - last) / period);
            beat = last + Math.Max(1, k) * period;
            return true;
        }
        beat = Beats[i];
        if (beat - pos > 2 * period)
        {
            // pos is before this stretch's first beat, or in a gap between stretches.
            if (i == 0 || pos - Beats[i - 1] > 2 * period) return false;
            double prev = Beats[i - 1];
            period = LocalPeriod(i - 1 > 0 ? i - 1 : 1);
            double k = Math.Ceiling((from - prev) / period);
            beat = prev + Math.Max(1, k) * period;
        }
        return true;
    }

    private double LocalStrength(int i)
    {
        if (Strength.Count != Beats.Count) return Confidence;
        int lo = Math.Max(0, i - 4), hi = Math.Min(Beats.Count - 1, i + 4);
        double sum = 0;
        for (int j = lo; j <= hi; j++) sum += Strength[j];
        return sum / (hi - lo + 1);
    }

    private int LowerBound(double value)
    {
        int lo = 0, hi = Beats.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (Beats[mid] < value) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    /// <summary>The mean of up to four intervals either side of beat <paramref name="i"/>, leaving out gaps (more than 1.5 times the median).</summary>
    private double LocalPeriod(int i)
    {
        var intervals = new List<double>();
        for (int j = Math.Max(1, i - 4); j <= Math.Min(Beats.Count - 1, i + 4); j++) intervals.Add(Beats[j] - Beats[j - 1]);
        if (intervals.Count == 0) return 0;
        var sorted = intervals.OrderBy(v => v).ToList();
        double median = sorted[sorted.Count / 2];
        var kept = intervals.Where(v => v <= 1.5 * median && v >= median / 1.5).ToList();
        return kept.Count > 0 ? kept.Average() : median;
    }
}
