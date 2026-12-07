using StemSplitter.Core.Player;

namespace StemSplitter.Core.Tempo;

/// <summary>Where a point went when snapped (<see cref="BeatSnap.Snap"/>).</summary>
/// <param name="Sample">The point, in source samples: on the grid when <paramref name="Snapped"/>, else unchanged.</param>
/// <param name="Snapped">True when the point was moved onto a beat or bar start.</param>
/// <param name="Beat">The beat it sits before (an index into <see cref="TempoGrid.Beats"/>), or -1 when not snapped.</param>
public readonly record struct SnapResult(long Sample, bool Snapped, int Beat);

/// <summary>Where a loop's edges sit on the grid (<see cref="BeatSnap.Classify"/>).</summary>
/// <param name="Snap">Bar starts, beats, or neither.</param>
/// <param name="Bars">The length in whole bars when both edges are on the grid and it spans a whole number of bars, else null.</param>
/// <param name="StartBeat">The start's beat (an index into <see cref="TempoGrid.Beats"/>), or -1 off the grid.</param>
/// <param name="EndBeat">The end's beat, or -1 off the grid.</param>
public readonly record struct LoopOnGrid(LoopSnap Snap, int? Bars, int StartBeat, int EndBeat);

/// <summary>
/// The snap rules for loop edges, in source samples on the grid in effect (<see cref="TempoGrid"/>). Pure functions; the
/// player applies them before <see cref="LoopMath.Resolve"/> has the last word on the region.
/// </summary>
/// <remarks>
/// <para><b>Trust.</b> A point snaps only where the grid is trusted (<see cref="TempoGrid.Usable"/>) and onto a beat
/// that is trusted; anywhere else it stays where the user put it and nothing is said, so a loop works as it did in 2.0.</para>
/// <para><b>Lead.</b> A snapped edge sits <see cref="LeadSeconds"/> before its beat, so the loop's declick fade
/// (<see cref="LoopMath.WrapGain"/>) ends before the hit instead of softening it.</para>
/// <para><b>Bars</b> come from the grid's real beats, not from bpm arithmetic, so a loop on a song that drifts still
/// lands on its hits.</para>
/// </remarks>
public static class BeatSnap
{
    /// <summary>
    /// How far before its beat a snapped edge sits, in seconds: the declick fade (5 ms) plus room for a detected beat
    /// that lands a little after the hit's attack. Measured, not yet heard: 17 ms is the smallest lead that keeps the
    /// first hit after the wrap whole (within 0.2 dB of it played straight through) and the seam free of clicks on 95 %
    /// of one-bar loops in each of three songs (<c>native/tests/tools/LoopSeamBench</c>, B10). 5 ms clipped the hit on
    /// about a quarter of the bars.
    /// </summary>
    public const double LeadSeconds = 0.017;

    /// <summary>An edge this close to where a beat's snapped edge would be (seconds) counts as on that beat.</summary>
    public const double OnGridSeconds = 0.004;

    /// <summary>The longest loop <see cref="Bars"/> makes, in bars.</summary>
    public const int MaxBars = 64;

    /// <summary><see cref="LeadSeconds"/> in samples at <paramref name="sampleRate"/>.</summary>
    public static long LeadSamples(int sampleRate) => (long)Math.Round(LeadSeconds * sampleRate);

    /// <summary>Where an edge on beat <paramref name="beat"/> sits: the lead before it, and never before the track's start.</summary>
    public static long EdgeAt(TempoGrid grid, int beat) => Math.Max(0, (long)Math.Round(grid.Beats[beat]) - LeadSamples(grid.SampleRate));

    /// <summary>
    /// <paramref name="sample"/> moved onto the edge of the nearest beat or bar start (<paramref name="unit"/>) when the
    /// grid there is trusted; otherwise unchanged and not snapped. An edge already on a beat stays on it.
    /// </summary>
    public static SnapResult Snap(long sample, TempoGrid grid, LoopSnap unit)
    {
        double at = sample + LeadSamples(grid.SampleRate); // an edge placed before a beat belongs to that beat
        if (unit == LoopSnap.Off || !grid.IsTrustedAt(at)) return new(sample, false, -1);
        int beat = unit == LoopSnap.Bar ? grid.NearestBar(at) : grid.NearestBeat(at);
        if (beat < 0 || !grid.IsTrustedAt(grid.Beats[beat])) return new(sample, false, -1);
        return new(EdgeAt(grid, beat), true, beat);
    }

    /// <summary>
    /// The region [<paramref name="start"/>, <paramref name="end"/>) with the ends asked for snapped
    /// (<paramref name="snapStart"/>, <paramref name="snapEnd"/>). When snapping would leave it shorter than
    /// <paramref name="minLength"/> (both ends on the same beat), the end moves to the next beat or bar (or, when only the
    /// start snapped, the start to the one before); failing that the region is left unsnapped.
    /// </summary>
    public static (long Start, long End) SnapRegion(long start, long end, bool snapStart, bool snapEnd, TempoGrid grid, LoopSnap unit, long minLength)
    {
        if (unit == LoopSnap.Off) return (start, end);
        var a = snapStart ? Snap(start, grid, unit) : new SnapResult(start, false, -1);
        var b = snapEnd ? Snap(end, grid, unit) : new SnapResult(end, false, -1);
        long s = a.Sample, e = b.Sample, min = Math.Max(1, minLength);
        if (e - s >= min) return (s, e);
        if (b.Snapped && NextUnit(grid, b.Beat, unit) is >= 0 and var next) e = EdgeAt(grid, next);
        else if (a.Snapped && PreviousUnit(grid, a.Beat, unit) is >= 0 and var previous) s = EdgeAt(grid, previous);
        return e - s >= min ? (s, e) : (start, end);
    }

    /// <summary>The beat after <paramref name="beat"/> that is a whole <paramref name="unit"/> on (the next beat, or the next bar start), or -1.</summary>
    public static int NextUnit(TempoGrid grid, int beat, LoopSnap unit)
    {
        if (unit != LoopSnap.Bar) return beat + 1 < grid.Beats.Count ? beat + 1 : -1;
        int i = FirstBarAfter(grid, beat);
        return i < grid.Bars.Count ? grid.Bars[i] : -1;
    }

    /// <summary>The beat before <paramref name="beat"/> that is a whole <paramref name="unit"/> back (the beat before, or the bar start before), or -1.</summary>
    public static int PreviousUnit(TempoGrid grid, int beat, LoopSnap unit)
    {
        if (unit != LoopSnap.Bar) return beat - 1;
        int i = FirstBarAfter(grid, beat - 1) - 1; // the last bar start before beat
        return i >= 0 ? grid.Bars[i] : -1;
    }

    /// <summary>
    /// The trusted beat an edge sits on: the beat whose snapped edge (<see cref="EdgeAt"/>) is within
    /// <see cref="OnGridSeconds"/> of <paramref name="edge"/>, or -1.
    /// </summary>
    public static int BeatAtEdge(long edge, TempoGrid grid)
    {
        if (grid.Beats.Count == 0) return -1;
        int beat = grid.NearestBeat(edge + LeadSamples(grid.SampleRate));
        if (Math.Abs(EdgeAt(grid, beat) - edge) > OnGridSeconds * grid.SampleRate) return -1;
        return grid.IsTrustedAt(grid.Beats[beat]) ? beat : -1;
    }

    /// <summary>
    /// What the loop [<paramref name="start"/>, <paramref name="end"/>) sits on in <paramref name="grid"/>: bar starts
    /// at both ends, beats at both ends, or neither; and its length in whole bars when it has one (bar starts to bar
    /// starts, or beats a whole number of bars apart, as a 2-bar loop from the second beat is). Worked out from the
    /// edges, so it follows the grid when the grid is corrected.
    /// </summary>
    public static LoopOnGrid Classify(long start, long end, TempoGrid grid)
    {
        int s = BeatAtEdge(start, grid), e = s < 0 ? -1 : BeatAtEdge(end, grid);
        if (s < 0 || e <= s) return new(LoopSnap.Off, null, -1, -1);
        if (grid.IsBarStart(s) && grid.IsBarStart(e))
        {
            int bars = grid.BarIndexAt(grid.Beats[e]) - grid.BarIndexAt(grid.Beats[s]);
            if (bars > 0) return new(LoopSnap.Bar, bars, s, e);
        }
        int beats = e - s;
        return new(LoopSnap.Beat, beats % grid.BeatsPerBar == 0 ? beats / grid.BeatsPerBar : null, s, e);
    }

    /// <summary>
    /// The loop of <paramref name="count"/> bars that <c>loop.bars</c> makes from <paramref name="from"/>: it starts on the
    /// bar start at or before it (the beat, when <paramref name="unit"/> is <see cref="LoopSnap.Beat"/>) and ends
    /// <paramref name="count"/> real bars later (bars of beats, from the beat). Null, with <paramref name="noGrid"/> true,
    /// when the grid there is not trusted; null with it false when the grid has not that many beats after it.
    /// </summary>
    public static (long Start, long End)? Bars(TempoGrid grid, long from, int count, LoopSnap unit, out bool noGrid)
    {
        noGrid = true;
        double at = from + LeadSamples(grid.SampleRate);
        if (count < 1 || !grid.IsTrustedAt(at)) return null;
        int first;
        if (unit == LoopSnap.Beat) first = grid.BeatAtOrBefore(at);
        else
        {
            int bar = grid.BarIndexAt(at);
            first = bar >= 0 ? grid.Bars[bar] : -1;
        }
        if (first < 0 || !grid.IsTrustedAt(grid.Beats[first])) return null;
        noGrid = false;
        int last;
        if (unit == LoopSnap.Beat)
        {
            long k = first + (long)count * grid.BeatsPerBar;
            last = k < grid.Beats.Count ? (int)k : -1;
        }
        else
        {
            int bar = grid.BarIndexAt(grid.Beats[first]);
            last = bar + count < grid.Bars.Count ? grid.Bars[bar + count] : -1;
        }
        return last < 0 ? null : (EdgeAt(grid, first), EdgeAt(grid, last));
    }

    /// <summary>
    /// The loop moved back or forward (<paramref name="forward"/>) by its own length: by its bars or beats when it sits
    /// on the grid and the grid is trusted where it lands, else by its length in samples, kept inside the track.
    /// </summary>
    public static (long Start, long End) Shift(long start, long end, TempoGrid grid, bool forward, long numSamples)
    {
        var on = Classify(start, end, grid);
        int sign = forward ? 1 : -1;
        if (on.Snap == LoopSnap.Bar && on.Bars is { } bars)
        {
            int s = grid.BarIndexAt(grid.Beats[on.StartBeat]) + sign * bars, e = grid.BarIndexAt(grid.Beats[on.EndBeat]) + sign * bars;
            if (s >= 0 && e < grid.Bars.Count && Trusted(grid, grid.Bars[s], grid.Bars[e])) return (EdgeAt(grid, grid.Bars[s]), EdgeAt(grid, grid.Bars[e]));
        }
        else if (on.Snap == LoopSnap.Beat)
        {
            int n = on.EndBeat - on.StartBeat;
            int s = on.StartBeat + sign * n, e = on.EndBeat + sign * n;
            if (s >= 0 && e < grid.Beats.Count && Trusted(grid, s, e)) return (EdgeAt(grid, s), EdgeAt(grid, e));
        }
        long length = end - start;
        long moved = forward ? Math.Min(start + length, numSamples - length) : Math.Max(start - length, 0);
        moved = Math.Max(0, moved);
        return (moved, Math.Min(numSamples, moved + length));
    }

    /// <summary>
    /// The loop halved or doubled (<paramref name="doubled"/>), keeping its start: on the grid by bars or beats when it
    /// sits on it and the new end is trusted, else by its length in samples (a doubled one ends at the track's end at most).
    /// </summary>
    public static (long Start, long End) Scale(long start, long end, TempoGrid grid, bool doubled, long numSamples)
    {
        var on = Classify(start, end, grid);
        if (on.Snap != LoopSnap.Off)
        {
            int target = -1;
            if (on.Snap == LoopSnap.Bar && on.Bars is { } bars && (doubled || bars % 2 == 0))
            {
                int b = grid.BarIndexAt(grid.Beats[on.StartBeat]) + (doubled ? 2 * bars : bars / 2);
                if (b < grid.Bars.Count) target = grid.Bars[b];
            }
            else
            {
                int n = on.EndBeat - on.StartBeat;
                long m = doubled ? 2L * n : n / 2;
                if (m >= 1 && on.StartBeat + m < grid.Beats.Count) target = (int)(on.StartBeat + m);
            }
            if (target > on.StartBeat && Trusted(grid, target, target)) return (start, EdgeAt(grid, target));
        }
        long length = end - start;
        return doubled ? (start, Math.Min(numSamples, start + 2 * length)) : (start, start + length / 2);
    }

    private static bool Trusted(TempoGrid grid, int a, int b) => grid.IsTrustedAt(grid.Beats[a]) && grid.IsTrustedAt(grid.Beats[b]);

    /// <summary>The first index into <see cref="TempoGrid.Bars"/> whose beat is after <paramref name="beat"/>.</summary>
    private static int FirstBarAfter(TempoGrid grid, int beat)
    {
        var bars = grid.Bars;
        int lo = 0, hi = bars.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (bars[mid] <= beat) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }
}
