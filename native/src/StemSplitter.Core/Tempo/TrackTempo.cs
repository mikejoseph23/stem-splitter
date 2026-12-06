namespace StemSplitter.Core.Tempo;

/// <summary>The last loop set on a track, kept with its tempo (<c>tempo.tracks</c>) and brought back, turned off, when it is opened again.</summary>
/// <param name="Start">Where the loop starts, in seconds.</param>
/// <param name="End">Where it ends, in seconds; after <paramref name="Start"/>.</param>
public sealed record SavedLoop(double Start, double End);

/// <summary>
/// The user's correction of one track's beat grid, kept per track id in the settings file (<c>tempo.tracks</c>). Every
/// field is optional and the defaults mean "as detected". <see cref="Apply"/> turns a detected grid plus this correction
/// into the grid in effect (<see cref="TempoGrid"/>). Immutable.
/// </summary>
/// <param name="Bpm">
/// A tempo tapped or typed for the track (beats per minute, before <paramref name="Factor"/>), or null to keep the
/// detected one. With an <paramref name="AnchorSeconds"/> it builds a steady grid across the whole track; without one
/// (an entry saved by 2.0) it sets only how fast the count-in clicks, as it did then.
/// </param>
/// <param name="AnchorSeconds">Where one beat of a manual tempo is, in seconds of the track: the phase of the steady grid.</param>
/// <param name="Factor">0.5 keeps every other beat, 2 puts one midway between each pair, 1 leaves them (the usual octave error).</param>
/// <param name="NudgeMs">Moves every beat later (positive) or earlier, in milliseconds; at most half a beat either way.</param>
/// <param name="BarStartSeconds">A beat where a bar starts ("bar starts here"), in seconds, or null: bars then start on the first beat of each analysed stretch.</param>
/// <param name="BeatsPerBar">Beats in a bar, <see cref="MinBeatsPerBar"/> to <see cref="MaxBeatsPerBar"/> (the app offers 3, 4 and 6).</param>
/// <param name="Loop">The last loop set on the track, or null. Not a correction: it does not change the grid.</param>
public sealed record TrackTempo(
    double? Bpm = null,
    double? AnchorSeconds = null,
    double Factor = 1,
    double NudgeMs = 0,
    double? BarStartSeconds = null,
    int BeatsPerBar = TrackTempo.DefaultBeatsPerBar,
    SavedLoop? Loop = null)
{
    /// <summary>Beats in a bar unless the user says otherwise.</summary>
    public const int DefaultBeatsPerBar = 4;

    /// <summary>The fewest beats in a bar.</summary>
    public const int MinBeatsPerBar = 2;

    /// <summary>The most beats in a bar.</summary>
    public const int MaxBeatsPerBar = 12;

    /// <summary>The largest nudge stored, in milliseconds: half a beat at the slowest tempo (30 bpm). The grid in effect clamps it to half of its own beat.</summary>
    public const double MaxNudgeMs = 1000;

    /// <summary>No correction: the detected grid as it is.</summary>
    public static TrackTempo None { get; } = new();

    /// <summary>True for a factor this record accepts: 0.5, 1 or 2.</summary>
    public static bool IsValidFactor(double factor) => factor is 0.5 or 1 or 2;

    /// <summary>True for a beat count this record accepts.</summary>
    public static bool IsValidBeatsPerBar(int beats) => beats is >= MinBeatsPerBar and <= MaxBeatsPerBar;

    /// <summary>True when any field of the correction differs from "as detected" (the saved <see cref="Loop"/> is not one).</summary>
    public bool IsCorrected =>
        Bpm is not null || AnchorSeconds is not null || Factor != 1 || NudgeMs != 0 || BarStartSeconds is not null || BeatsPerBar != DefaultBeatsPerBar;

    /// <summary>True when the manual tempo has a phase: it builds a steady grid of its own.</summary>
    public bool IsAnchored => Bpm is not null && AnchorSeconds is not null;

    /// <summary>
    /// The grid in effect for a track of <paramref name="numSamples"/> samples (0 when unknown) at
    /// <paramref name="sampleRate"/>: this correction applied to <paramref name="detected"/> (null when nothing is detected yet).
    /// </summary>
    public TempoGrid Apply(BeatGrid? detected, long numSamples, int sampleRate) => TempoGrid.Build(detected, this, numSamples, sampleRate);

    /// <summary>
    /// <paramref name="nudgeMs"/> limited to half of a beat <paramref name="periodSamples"/> long at
    /// <paramref name="sampleRate"/> (and to <see cref="MaxNudgeMs"/>); with no beat (0) only to <see cref="MaxNudgeMs"/>.
    /// Rounded to a tenth of a millisecond.
    /// </summary>
    public static double ClampNudge(double nudgeMs, double periodSamples, int sampleRate)
    {
        if (!double.IsFinite(nudgeMs)) return 0;
        double limit = MaxNudgeMs;
        if (periodSamples > 0 && sampleRate > 0) limit = Math.Min(limit, Math.Floor(500.0 * periodSamples / sampleRate * 10) / 10);
        return Math.Round(Math.Clamp(nudgeMs, -limit, limit), 1);
    }

    /// <summary>
    /// The detected beat nearest <paramref name="sample"/> that the grid trusts (its strength at least
    /// <see cref="BeatGrid.Usable"/>, on a grid that is usable), no further than <paramref name="maxDistance"/> samples
    /// away; null when there is none. A manual tempo anchors here, so its beats sit on the drums' own hits.
    /// </summary>
    public static double? TrustedBeatNear(BeatGrid? detected, double sample, double maxDistance = double.PositiveInfinity)
    {
        if (detected is not { IsUsable: true } g) return null;
        bool strengths = g.Strength.Count == g.Beats.Count;
        double? best = null;
        double bestDistance = maxDistance;
        int i = LowerBound(g.Beats, sample);
        // Walk outwards from the insertion point; stop each way once past the best distance.
        for (int j = i; j < g.Beats.Count && g.Beats[j] - sample <= bestDistance; j++)
        {
            if (strengths && g.Strength[j] < BeatGrid.Usable) continue;
            bestDistance = g.Beats[j] - sample;
            best = g.Beats[j];
            break;
        }
        for (int j = i - 1; j >= 0 && sample - g.Beats[j] <= bestDistance; j--)
        {
            if (strengths && g.Strength[j] < BeatGrid.Usable) continue;
            best = g.Beats[j];
            break;
        }
        return best;
    }

    internal static int LowerBound(IReadOnlyList<double> values, double value)
    {
        int lo = 0, hi = values.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (values[mid] < value) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }
}
