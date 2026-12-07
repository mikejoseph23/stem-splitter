using StemSplitter.Core.Player;
using StemSplitter.Core.Tempo;

namespace StemSplitter.Core.Tests;

/// <summary>The snap rules: snapping edges to beats and bars, what a loop sits on, and the loop.bars, shift and scale rules.</summary>
public class BeatSnapTests
{
    private const int Sr = 44100;
    private const long T = 22050;          // a beat at 120 bpm
    private const long Phase = 1000;       // the first beat
    private const long Length = 2_000_000; // about 45 s
    private static readonly long Lead = BeatSnap.LeadSamples(Sr);

    private static TempoGrid Grid(double confidence = 1, TrackTempo? correction = null, double[]? beats = null)
    {
        beats ??= Enumerable.Range(0, 80).Select(i => (double)(Phase + i * T)).ToArray();
        var detected = new BeatGrid(120, confidence, beats, beats.Select(_ => confidence).ToArray(), Sr);
        return TempoGrid.Build(detected, correction ?? TrackTempo.None, Length, Sr);
    }

    /// <summary>Where an edge on beat <paramref name="k"/> of the steady grid sits.</summary>
    private static long Edge(int k) => Phase + k * T - Lead;

    [Fact]
    public void A_point_snaps_to_just_before_the_nearest_beat_or_bar_start_and_an_edge_stays_put()
    {
        var grid = Grid();
        Assert.Equal(750, Lead); // 17 ms at 44.1 kHz
        Assert.Equal(new SnapResult(Edge(3), true, 3), BeatSnap.Snap(Phase + 3 * T + 3000, grid, LoopSnap.Beat));
        Assert.Equal(new SnapResult(Edge(4), true, 4), BeatSnap.Snap(Phase + 3 * T + T / 2 + 10, grid, LoopSnap.Beat));
        Assert.Equal(new SnapResult(Edge(4), true, 4), BeatSnap.Snap(Phase + 5 * T + 100, grid, LoopSnap.Bar)); // bars start on beats 0, 4, 8...
        Assert.Equal(new SnapResult(Edge(8), true, 8), BeatSnap.Snap(Phase + 6 * T + 100, grid, LoopSnap.Bar));
        Assert.Equal(new SnapResult(Edge(3), true, 3), BeatSnap.Snap(Edge(3), grid, LoopSnap.Beat)); // already on it
        Assert.Equal(new SnapResult(12345, false, -1), BeatSnap.Snap(12345, grid, LoopSnap.Off));
    }

    [Fact]
    public void The_lead_is_longer_than_the_declick_so_the_fade_in_ends_before_the_beat()
    {
        int fade = new PlayerOptions().LoopFadeFrames;
        Assert.True(BeatSnap.LeadSamples(44100) > fade, $"lead {BeatSnap.LeadSamples(44100)} frames, declick {fade}");
    }

    [Fact]
    public void Where_the_grid_is_not_trusted_the_point_stays_where_it_was()
    {
        Assert.Equal(new SnapResult(Phase + 3 * T + 3000, false, -1), BeatSnap.Snap(Phase + 3 * T + 3000, Grid(confidence: 0.2), LoopSnap.Beat));
        var grid = Grid();
        long pastTheBeats = Phase + 80 * T + 5000;
        Assert.Equal(new SnapResult(pastTheBeats, false, -1), BeatSnap.Snap(pastTheBeats, grid, LoopSnap.Beat));
        Assert.Equal(new SnapResult(5, false, -1), BeatSnap.Snap(5, TempoGrid.None(Sr), LoopSnap.Bar));
    }

    [Fact]
    public void Both_ends_on_the_same_beat_move_the_end_to_the_next_one_and_the_kept_end_is_not_snapped()
    {
        var grid = Grid();
        long a = Phase + 3 * T - 2000, b = Phase + 3 * T + 3000;
        Assert.Equal((Edge(3), Edge(4)), BeatSnap.SnapRegion(a, b, true, true, grid, LoopSnap.Beat, 10));
        Assert.Equal((Edge(4), Edge(8)), BeatSnap.SnapRegion(Phase + 4 * T + 50, Phase + 5 * T, true, true, grid, LoopSnap.Bar, 10));
        Assert.Equal((Edge(3), b + 9999), BeatSnap.SnapRegion(a, b + 9999, true, false, grid, LoopSnap.Beat, 10)); // only the start was asked for
        Assert.Equal((a, b), BeatSnap.SnapRegion(a, b, true, true, grid, LoopSnap.Off, 10));
        // Only the start given, and it snaps onto the kept end: the start goes back a beat.
        Assert.Equal((Edge(2), Edge(3)), BeatSnap.SnapRegion(Phase + 3 * T - 3000, Edge(3), true, false, grid, LoopSnap.Beat, 10));
    }

    [Fact]
    public void A_loop_on_bar_starts_reports_its_bars_one_on_beats_reports_beats_and_anything_else_is_off()
    {
        var grid = Grid();
        Assert.Equal(new LoopOnGrid(LoopSnap.Bar, 4, 4, 20), BeatSnap.Classify(Edge(4), Edge(20), grid));
        Assert.Equal(new LoopOnGrid(LoopSnap.Beat, null, 4, 6), BeatSnap.Classify(Edge(4), Edge(6), grid));
        Assert.Equal(new LoopOnGrid(LoopSnap.Beat, 1, 5, 9), BeatSnap.Classify(Edge(5), Edge(9), grid));    // a bar long, from the second beat
        Assert.Equal(LoopSnap.Off, BeatSnap.Classify(Edge(4) + 1000, Edge(20), grid).Snap);
        Assert.Equal(LoopSnap.Off, BeatSnap.Classify(Edge(4), Length, grid).Snap);                       // to the end of the track
        Assert.Equal(LoopSnap.Bar, BeatSnap.Classify(Edge(4) + 100, Edge(20) - 100, grid).Snap);         // within 4 ms counts
        Assert.Equal(LoopSnap.Off, BeatSnap.Classify(Edge(4), Edge(20), Grid(confidence: 0.2)).Snap);

        // A correction moves the grid, not the loop: nudged 10 ms it no longer sits on it; doubled, its beats are still beats.
        Assert.Equal(LoopSnap.Off, BeatSnap.Classify(Edge(4), Edge(20), Grid(correction: new TrackTempo(NudgeMs: 10))).Snap);
        Assert.Equal(new LoopOnGrid(LoopSnap.Bar, 8, 8, 40), BeatSnap.Classify(Edge(4), Edge(20), Grid(correction: new TrackTempo(Factor: 2))));
        Assert.Equal(new LoopOnGrid(LoopSnap.Beat, null, 4, 20), BeatSnap.Classify(Edge(4), Edge(20), Grid(correction: new TrackTempo(BeatsPerBar: 3)))); // 16 beats in 3/4
    }

    [Fact]
    public void Loop_bars_starts_on_the_bar_or_beat_at_or_before_the_point_and_counts_real_beats()
    {
        var grid = Grid();
        Assert.Equal((Edge(4), Edge(20)), BeatSnap.Bars(grid, Phase + 6 * T + 10, 4, LoopSnap.Bar, out bool noGrid));
        Assert.False(noGrid);
        Assert.Equal((Edge(4), Edge(8)), BeatSnap.Bars(grid, Edge(4), 1, LoopSnap.Bar, out _));        // the playhead on an edge
        Assert.Equal((Edge(6), Edge(14)), BeatSnap.Bars(grid, Phase + 6 * T + 10, 2, LoopSnap.Beat, out _));

        Assert.Null(BeatSnap.Bars(Grid(confidence: 0.2), Phase + 6 * T, 4, LoopSnap.Bar, out noGrid));
        Assert.True(noGrid);
        Assert.Null(BeatSnap.Bars(grid, Phase + 72 * T + 10, 4, LoopSnap.Bar, out noGrid)); // not 4 bars of beats left
        Assert.False(noGrid);

        // On a song that drifts the end is the real beat, not the tempo's arithmetic.
        var drifting = Enumerable.Range(0, 40).Select(i => Phase + i * T + i * i * 20.0).ToArray();
        var g = Grid(beats: drifting);
        Assert.Equal(((long)Math.Round(drifting[8]) - Lead, (long)Math.Round(drifting[24]) - Lead), BeatSnap.Bars(g, (long)drifting[9], 4, LoopSnap.Bar, out _));
    }

    [Fact]
    public void Shift_moves_by_bars_or_beats_on_the_grid_and_by_seconds_off_it_inside_the_track()
    {
        var grid = Grid();
        Assert.Equal((Edge(20), Edge(36)), BeatSnap.Shift(Edge(4), Edge(20), grid, forward: true, Length));
        Assert.Equal((Edge(5), Edge(7)), BeatSnap.Shift(Edge(7), Edge(9), grid, forward: false, Length));
        Assert.Equal((0L, Edge(20) - Edge(4)), BeatSnap.Shift(Edge(4), Edge(20), grid, forward: false, Length)); // no 4 bars before it: seconds, from the top
        Assert.Equal((3000L, 5000L), BeatSnap.Shift(1000, 3000, grid, forward: true, Length));
        Assert.Equal((0L, 2000L), BeatSnap.Shift(1000, 3000, grid, forward: false, Length));          // kept inside the track
        Assert.Equal((Length - 2000, Length), BeatSnap.Shift(Length - 3000, Length - 1000, grid, forward: true, Length));
        // Moving off the beats falls back to seconds.
        Assert.Equal((Edge(76), Edge(76) + (Edge(76) - Edge(72))), BeatSnap.Shift(Edge(72), Edge(76), grid, forward: true, Length));
    }

    [Fact]
    public void Scale_keeps_the_start_and_stays_on_the_grid_when_it_was_on_it()
    {
        var grid = Grid();
        Assert.Equal((Edge(4), Edge(12)), BeatSnap.Scale(Edge(4), Edge(20), grid, doubled: false, Length)); // 4 bars to 2
        Assert.Equal((Edge(4), Edge(36)), BeatSnap.Scale(Edge(4), Edge(20), grid, doubled: true, Length));  // to 8
        Assert.Equal((Edge(4), Edge(6)), BeatSnap.Scale(Edge(4), Edge(8), grid, doubled: false, Length));   // 1 bar to 2 beats
        Assert.Equal((Edge(4), Edge(10)), BeatSnap.Scale(Edge(4), Edge(16), grid, doubled: false, Length)); // 3 bars to 6 beats
        Assert.Equal((1000L, 2000L), BeatSnap.Scale(1000, 3000, grid, doubled: false, Length));
        Assert.Equal((1000L, 5000L), BeatSnap.Scale(1000, 3000, grid, doubled: true, Length));
        Assert.Equal((Length - 3000, Length), BeatSnap.Scale(Length - 3000, Length - 1000, grid, doubled: true, Length));
    }

    [Fact]
    public void A_snapped_end_behind_the_playhead_widens_the_close_grace_by_the_snap_distance()
    {
        long grace = LoopMath.CloseGrace(Sr, 0);
        Assert.Equal((long)(0.3 * Sr), grace);
        Assert.Equal(grace + 9000, LoopMath.CloseGrace(Sr, 9000));
        Assert.Equal(grace, LoopMath.CloseGrace(Sr, -500)); // snapped ahead: nothing to widen
        Assert.True(LoopMath.Closes(10_000 + grace, 1000, 10_000, grace));
        Assert.False(LoopMath.Closes(10_001 + grace, 1000, 10_000, grace));
        Assert.False(LoopMath.Closes(9_000, 1000, 10_000, grace));   // the end is ahead: played on to
        Assert.False(LoopMath.Closes(10_500, 11_000, 10_000, grace)); // before the start
    }
}
