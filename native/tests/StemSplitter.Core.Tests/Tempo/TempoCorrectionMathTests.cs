using StemSplitter.Core.Tempo;

namespace StemSplitter.Core.Tests.Tempo;

/// <summary>
/// The corrections on the grid in effect, across the tempos a player meets (72, 90, 120 and 174 bpm): half and double land
/// within 2 ms of where the beats are, a manual tempo is steady and passes through its anchor, and bars count from the
/// bar start on both sides of it. Complements <see cref="TempoGridTests"/>, which holds the 120 bpm cases.
/// </summary>
public class TempoCorrectionMathTests
{
    private const int Sr = 44100;
    private const double TwoMs = 0.002 * Sr;

    /// <summary>A detected grid: <paramref name="count"/> beats from <paramref name="phase"/>, each off its true place by up to half a millisecond.</summary>
    private static (BeatGrid Grid, double Period) Detected(double bpm, int count, double phase = 3000)
    {
        double period = 60.0 * Sr / bpm;
        var beats = Enumerable.Range(0, count).Select(k => phase + k * period + 0.0005 * Sr * Math.Sin(k * 1.7)).ToArray();
        return (new BeatGrid(bpm, 0.9, beats, beats.Select(_ => 0.9).ToArray(), Sr), period);
    }

    private static void AssertBeats(IEnumerable<double> expected, IReadOnlyList<double> actual, string what)
    {
        var want = expected.ToArray();
        Assert.True(want.Length == actual.Count, $"{what}: expected {want.Length} beats, got {actual.Count}");
        for (int i = 0; i < want.Length; i++)
            Assert.True(Math.Abs(want[i] - actual[i]) <= TwoMs, $"{what}: beat {i} is {(actual[i] - want[i]) / Sr * 1000:0.00} ms from where it should be");
    }

    [Theory]
    [InlineData(72)]
    [InlineData(90)]
    [InlineData(120)]
    [InlineData(174)]
    public void Double_puts_every_beat_within_2_ms_of_where_half_beats_fall(double bpm)
    {
        var (grid, period) = Detected(bpm, 40);
        var g = new TrackTempo(Factor: 2).Apply(grid, 0, Sr);
        Assert.Equal(Math.Round(bpm * 2, 2), g.Bpm);
        AssertBeats(Enumerable.Range(0, 79).Select(k => 3000 + k * period / 2), g.Beats, $"double at {bpm}");
    }

    [Theory]
    [InlineData(72)]
    [InlineData(90)]
    [InlineData(120)]
    [InlineData(174)]
    public void Half_keeps_every_other_beat_and_follows_the_bar_start_to_the_other_half(double bpm)
    {
        var (grid, period) = Detected(bpm, 40);
        var even = new TrackTempo(Factor: 0.5).Apply(grid, 0, Sr);
        Assert.Equal(Math.Round(bpm / 2, 2), even.Bpm);
        AssertBeats(Enumerable.Range(0, 20).Select(k => 3000 + 2 * k * period), even.Beats, $"half at {bpm}");

        // A bar starting on beat 7 (an odd one) keeps the odd beats, and that beat is the bar start.
        double seven = 3000 + 7 * period;
        var odd = new TrackTempo(Factor: 0.5, BarStartSeconds: seven / Sr).Apply(grid, 0, Sr);
        AssertBeats(Enumerable.Range(0, 20).Select(k => 3000 + (2 * k + 1) * period), odd.Beats, $"half with the bar start on an odd beat at {bpm}");
        Assert.True(Math.Abs(odd.Beats[odd.BarStartIndex] - seven) <= TwoMs);
        Assert.True(odd.IsBarStart(odd.BarStartIndex));

        // The same bar start on an even beat keeps the even beats.
        double six = 3000 + 6 * period;
        var evenBar = new TrackTempo(Factor: 0.5, BarStartSeconds: six / Sr).Apply(grid, 0, Sr);
        AssertBeats(Enumerable.Range(0, 20).Select(k => 3000 + 2 * k * period), evenBar.Beats, $"half with the bar start on an even beat at {bpm}");
    }

    [Theory]
    [InlineData(72)]
    [InlineData(90)]
    [InlineData(120)]
    [InlineData(174)]
    public void Half_then_double_of_a_steady_grid_comes_back_to_the_detected_beats(double bpm)
    {
        var (grid, _) = Detected(bpm, 40);
        var half = new TrackTempo(Factor: 0.5).Apply(grid, 0, Sr);
        // Doubling the halved grid is the detected grid's beats again, to within the jitter of the beats that were left out.
        var again = new TrackTempo(Factor: 2).Apply(half.AsBeatGrid() ?? grid, 0, Sr);
        Assert.Equal(Math.Round(bpm, 2), again.Bpm);
        AssertBeats(grid.Beats.Take(37), again.Beats.Take(37).ToArray(), $"half then double at {bpm}");
    }

    [Theory]
    [InlineData(72, 0.0)]
    [InlineData(90, 0.37)]
    [InlineData(120, 3.1)]
    [InlineData(174, 9.9)]
    public void A_manual_tempo_with_an_anchor_is_steady_and_has_a_beat_on_the_anchor_at_any_factor(double bpm, double anchor)
    {
        long length = 10 * Sr;
        foreach (double factor in new[] { 0.5, 1, 2 })
        {
            var g = new TrackTempo(Bpm: bpm, AnchorSeconds: anchor, Factor: factor).Apply(null, length, Sr);
            double period = 60.0 * Sr / (bpm * factor);
            Assert.True(g.Manual);
            Assert.Equal(Math.Round(bpm * factor, 2), g.Bpm);
            Assert.InRange(g.Beats[0], 0, period);
            Assert.All(g.Beats.Zip(g.Beats.Skip(1)), p => Assert.Equal(period, p.Second - p.First, 5));
            int at = g.NearestBeat(anchor * Sr);
            Assert.Equal(anchor * Sr, g.Beats[at], 5);
            Assert.True(g.IsBarStart(at), $"bars of a manual grid count from its anchor (factor {factor})");
            Assert.True(g.IsTrustedAt(anchor * Sr));
        }
    }

    [Fact]
    public void A_manual_tempo_ignores_the_detected_beats_and_a_nudge_moves_its_anchor_beat_with_the_rest()
    {
        var (detected, _) = Detected(120, 40, phase: 777);
        long length = 10 * Sr;
        var plain = new TrackTempo(Bpm: 100, AnchorSeconds: 2.0).Apply(detected, length, Sr);
        var nudged = new TrackTempo(Bpm: 100, AnchorSeconds: 2.0, NudgeMs: 12).Apply(detected, length, Sr);
        Assert.Equal(100, plain.Bpm);
        Assert.InRange(nudged.Beats.Count, plain.Beats.Count - 1, plain.Beats.Count + 1); // a beat may fall off an end
        int a = plain.NearestBeat(2.0 * Sr), b = nudged.NearestBeat(2.0 * Sr + 0.012 * Sr);
        Assert.Equal(plain.Beats[a] + 0.012 * Sr, nudged.Beats[b], 5);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(6)]
    public void A_bar_start_in_the_middle_numbers_the_bars_before_it_with_the_same_beats_per_bar(int beatsPerBar)
    {
        var (grid, period) = Detected(100, 40);
        double barStart = 3000 + 10 * period;
        var g = new TrackTempo(BeatsPerBar: beatsPerBar, BarStartSeconds: barStart / Sr).Apply(grid, 0, Sr);
        Assert.Equal(10, g.BarStartIndex);
        for (int i = 0; i < g.Beats.Count; i++)
        {
            bool start = ((i - 10) % beatsPerBar + beatsPerBar) % beatsPerBar == 0;
            Assert.Equal(start, g.IsBarStart(i));
            Assert.Equal(((i - 10) % beatsPerBar + beatsPerBar) % beatsPerBar, g.BeatInBar(i));
        }
        Assert.Equal(10 % beatsPerBar, g.Bars[0]); // the bars before the start run back to the first beat that starts one
        Assert.Contains(10, g.Bars);
        Assert.Equal(beatsPerBar, g.BeatsPerBar);
    }

    [Fact]
    public void A_manual_grid_with_a_bar_start_in_the_middle_counts_the_bars_before_the_anchor_too()
    {
        long length = 20 * Sr;
        var g = new TrackTempo(Bpm: 120, AnchorSeconds: 0.5, BarStartSeconds: 8.0, BeatsPerBar: 3).Apply(null, length, Sr);
        int start = g.NearestBeat(8.0 * Sr);
        Assert.Equal(start, g.BarStartIndex);
        Assert.True(g.IsBarStart(start));
        Assert.True(g.IsBarStart(start - 3));
        Assert.True(g.IsBarStart(start + 3));
        Assert.False(g.IsBarStart(start - 1));
        Assert.Equal(2, g.BeatInBar(start - 1));
    }
}
