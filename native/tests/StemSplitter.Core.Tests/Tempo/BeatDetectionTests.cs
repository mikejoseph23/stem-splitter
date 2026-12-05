using StemSplitter.Core.Tempo;

namespace StemSplitter.Core.Tests.Tempo;

/// <summary>
/// Tempo and beat detection on synthetic drum tracks whose every beat is known: the tempo within 1 %, the beats within
/// 20 ms of the hits, the octave a musician would count, and a confidence that falls on material without a steady beat.
/// </summary>
public class BeatDetectionTests
{
    private const int Sr = SyntheticDrums.Sr;

    /// <summary>For each true beat away from the ends, how far (ms) the nearest detected beat is.</summary>
    private static double[] PhaseErrors(BeatGrid grid, double[] truth, double seconds, double from = 2)
    {
        var errors = new List<double>();
        foreach (double t in truth)
        {
            if (t < from || t > seconds - 2) continue;
            double s = t * Sr;
            double nearest = grid.Beats.MinBy(b => Math.Abs(b - s));
            errors.Add(Math.Abs(nearest - s) / Sr * 1000);
        }
        Assert.NotEmpty(errors);
        return errors.OrderBy(e => e).ToArray();
    }

    private static double Percentile(double[] sorted, double p) => sorted[(int)Math.Round(p * (sorted.Length - 1))];

    private static void AssertTempo(double expected, BeatGrid grid) =>
        Assert.True(Math.Abs(grid.Bpm - expected) <= 0.01 * expected, $"detected {grid.Bpm:0.00} bpm, expected {expected} within 1 %");

    [Theory]
    [InlineData(72.0)]
    [InlineData(96.0)]
    [InlineData(120.0)]
    [InlineData(128.0)]
    public void A_steady_groove_gives_its_tempo_and_beats_on_the_hits(double bpm)
    {
        var beats = SyntheticDrums.Steady(bpm, 30);
        var grid = BeatGrid.Detect(SyntheticDrums.Render(beats, 30), Sr);
        AssertTempo(bpm, grid);
        Assert.True(grid.IsUsable);
        Assert.True(Percentile(PhaseErrors(grid, beats, 30), 1.0) <= 20, "every beat within 20 ms");
    }

    [Theory]
    [InlineData(72.0, 1)]
    [InlineData(120.0, 2)]
    [InlineData(140.0, 3)]
    public void A_played_groove_with_noise_and_a_pad_under_it_still_gives_the_tempo(double bpm, int seed)
    {
        // Hits a few milliseconds early or late and of uneven strength, with noise and held chords bleeding through.
        var beats = SyntheticDrums.Steady(bpm, 30);
        var y = SyntheticDrums.Render(beats, 30, jitterMs: 6, seed: seed);
        SyntheticDrums.Mix(y, SyntheticDrums.Noise(30, 0.03, seed + 10));
        SyntheticDrums.Mix(y, SyntheticDrums.Pads(30, seed), 0.5);
        var grid = BeatGrid.Detect(y, Sr);
        AssertTempo(bpm, grid);
        Assert.True(grid.Confidence >= 0.5, $"confidence {grid.Confidence}");
        var errors = PhaseErrors(grid, beats, 30);
        Assert.True(Percentile(errors, 0.5) <= 10, $"median {Percentile(errors, 0.5):0.0} ms");
        Assert.True(Percentile(errors, 0.9) <= 20, $"90th percentile {Percentile(errors, 0.9):0.0} ms");
    }

    [Fact]
    public void Drum_and_bass_counts_at_174_not_at_half_time()
    {
        var beats = SyntheticDrums.Steady(174, 30);
        var grid = BeatGrid.Detect(SyntheticDrums.Render(beats, 30, twoStep: true, jitterMs: 3), Sr);
        AssertTempo(174, grid);
        Assert.True(Percentile(PhaseErrors(grid, beats, 30), 0.9) <= 20);
    }

    [Fact]
    public void A_swung_groove_gives_the_beat_not_the_swung_eighths()
    {
        var beats = SyntheticDrums.Steady(110, 30);
        var grid = BeatGrid.Detect(SyntheticDrums.Render(beats, 30, swing: 2.0 / 3, jitterMs: 4), Sr);
        AssertTempo(110, grid);
        Assert.True(Percentile(PhaseErrors(grid, beats, 30), 0.9) <= 20);
    }

    [Theory]
    [InlineData(220.0, 110.0)] // too fast to count: half
    [InlineData(55.0, 110.0)]  // too slow, with eighth-note hats: the eighths are the beat
    [InlineData(72.0, 72.0)]   // a ballad with eighth-note hats stays a ballad
    public void The_octave_is_the_one_between_70_and_180(double played, double counted)
    {
        var beats = SyntheticDrums.Steady(played, 30);
        var grid = BeatGrid.Detect(SyntheticDrums.Render(beats, 30, swing: played > 180 ? 0 : 0.5, jitterMs: 4), Sr);
        AssertTempo(counted, grid);
    }

    [Fact]
    public void A_tempo_ramp_is_followed_beat_by_beat()
    {
        var beats = SyntheticDrums.Ramp(100, 130, 60);
        var grid = BeatGrid.Detect(SyntheticDrums.Render(beats, 60, jitterMs: 4), Sr);
        Assert.True(Percentile(PhaseErrors(grid, beats, 60), 0.9) <= 20, "the grid stays on the hits as the tempo climbs");
        foreach (double at in new[] { 12.0, 30, 48 })
        {
            // The local tempo there: from the true beats either side.
            int i = Array.FindIndex(beats, b => b >= at);
            double truth = 60 / ((beats[i + 2] - beats[i - 2]) / 4);
            Assert.True(grid.TryBeatNear((long)(at * Sr), 0.08 * Sr, out _, out double period, out double sure));
            double local = 60.0 * Sr / period;
            Assert.True(Math.Abs(local - truth) <= 0.02 * truth, $"at {at} s: {local:0.0} bpm, the drums play {truth:0.0}");
            Assert.True(sure >= BeatGrid.Usable);
        }
    }

    [Fact]
    public void Six_seconds_of_drums_are_enough_for_the_tempo()
    {
        var beats = SyntheticDrums.Steady(120, 30);
        var y = SyntheticDrums.Render(beats, 30, jitterMs: 4);
        var grid = BeatGrid.Detect(y.AsSpan(0, 6 * Sr), Sr);
        AssertTempo(120, grid);
        Assert.True(grid.IsUsable);
    }

    [Fact]
    public void Silence_and_the_faint_bleed_of_a_song_without_drums_have_no_tempo()
    {
        var silence = BeatGrid.Detect(new float[20 * Sr], Sr);
        Assert.Equal(0, silence.Confidence);
        Assert.Empty(silence.Beats);
        Assert.False(silence.IsUsable);

        var beats = SyntheticDrums.Steady(120, 20);
        var bleed = BeatGrid.Detect(SyntheticDrums.Scale(SyntheticDrums.Render(beats, 20), 0.003), Sr); // about -50 dB
        Assert.Equal(0, bleed.Confidence);
    }

    [Fact]
    public void Material_without_a_steady_beat_is_not_trusted()
    {
        var rng = new Random(5);
        for (int k = 0; k < 4; k++)
        {
            var rubato = new List<double>();
            for (double t = 0.3; t < 30; t += 0.4 + rng.NextDouble() * 0.6) rubato.Add(t);
            var grid = BeatGrid.Detect(SyntheticDrums.Hits(rubato, 30, k), Sr);
            Assert.True(grid.Confidence < BeatGrid.Usable, $"rubato {k}: confidence {grid.Confidence}");
        }
        for (int k = 0; k < 2; k++)
        {
            Assert.True(BeatGrid.Detect(SyntheticDrums.Noise(20, 0.05, k), Sr).Confidence < 0.1, $"noise {k}");
            Assert.True(BeatGrid.Detect(SyntheticDrums.Pads(20, k), Sr).Confidence < 0.1, $"pads {k}");
        }
    }

    [Fact]
    public void A_steady_groove_is_trusted_far_more_than_rubato()
    {
        var beats = SyntheticDrums.Steady(100, 20);
        var groove = BeatGrid.Detect(SyntheticDrums.Render(beats, 20, jitterMs: 6), Sr);
        Assert.True(groove.Confidence >= 0.8, $"groove {groove.Confidence}");
        Assert.All(groove.Strength, s => Assert.InRange(s, 0, 1));
        Assert.Equal(groove.Beats.Count, groove.Strength.Count);
    }
}

/// <summary>The grid's lookups the count-in uses: the beat near a point, the local period, and where nothing was analysed.</summary>
public class BeatGridTests
{
    private const int Sr = 44100;

    private static BeatGrid Grid(params double[] beats) => new(120, 1, beats, beats.Select(_ => 1.0).ToArray(), Sr);

    [Fact]
    public void The_beat_near_a_point_is_the_next_one_or_one_just_before_within_the_tolerance()
    {
        var grid = Grid(1000, 23050, 45100, 67150, 89200);
        Assert.True(grid.TryBeatNear(30000, 0, out double beat, out double period, out double sure));
        Assert.Equal(45100, beat);
        Assert.Equal(22050, period, 6);
        Assert.Equal(1, sure);
        Assert.True(grid.TryBeatNear(45500, 1000, out beat, out _, out _));
        Assert.Equal(45100, beat); // 400 samples after a beat: that beat
    }

    [Fact]
    public void Just_past_the_last_beat_the_grid_carries_on_and_far_past_it_there_is_none()
    {
        var grid = Grid(0, 22050, 44100, 66150);
        Assert.True(grid.TryBeatNear(70000, 0, out double beat, out _, out _));
        Assert.Equal(88200, beat, 6);
        Assert.False(grid.TryBeatNear(66150 + 3 * 22050, 0, out _, out _, out _));
    }

    [Fact]
    public void A_point_before_the_first_beat_or_in_a_gap_between_analysed_stretches_has_no_grid()
    {
        var grid = Grid(441000, 463050, 485100, 507150, /* gap */ 1323000, 1345050, 1367100);
        Assert.False(grid.TryBeatNear(100000, 0, out _, out _, out _));
        Assert.False(grid.TryBeatNear(900000, 0, out _, out _, out _));
        Assert.True(grid.TryBeatNear(1330000, 0, out double beat, out double period, out _));
        Assert.Equal(1345050, beat);
        Assert.Equal(22050, period, 6); // the gap is not an interval
    }

    [Fact]
    public void The_confidence_near_a_point_is_that_of_the_beats_around_it()
    {
        var beats = Enumerable.Range(0, 20).Select(i => i * 22050.0).ToArray();
        var strength = beats.Select((_, i) => i < 10 ? 1.0 : 0.0).ToArray(); // a groove, then a break without drums
        var grid = new BeatGrid(120, 0.5, beats, strength, Sr);
        Assert.True(grid.TryBeatNear(2 * 22050, 0, out _, out _, out double sure));
        Assert.Equal(1, sure);
        Assert.True(grid.TryBeatNear(17 * 22050, 0, out _, out _, out sure));
        Assert.True(sure < BeatGrid.Usable);
    }
}
