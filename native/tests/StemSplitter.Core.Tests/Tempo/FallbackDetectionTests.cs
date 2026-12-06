using StemSplitter.Core.Tempo;

namespace StemSplitter.Core.Tests.Tempo;

/// <summary>
/// The fallback to the mix (bass and other) where the drums fail, on synthetic parts whose every beat is known: a song
/// without drums gets its tempo from the mix, a drum break keeps its grid, and material without a pulse (a pad, rubato)
/// stays untrusted, because loops would snap to a wrong grid.
/// </summary>
public class FallbackDetectionTests
{
    private const int Sr = SyntheticDrums.Sr;

    private static float[] Band(double[] beats, double seconds) =>
        SyntheticDrums.Mix(SyntheticDrums.Bass(beats, seconds), SyntheticDrums.Chords(beats, seconds));

    /// <summary>How far (ms) the grid's nearest beat is from each true beat between <paramref name="from"/> and <paramref name="to"/> seconds.</summary>
    private static double[] PhaseErrors(BeatGrid grid, double[] truth, double from, double to)
    {
        var errors = truth.Where(t => t >= from && t <= to)
            .Select(t => grid.Beats.Min(b => Math.Abs(b - t * Sr)) / Sr * 1000)
            .OrderBy(e => e).ToArray();
        Assert.NotEmpty(errors);
        return errors;
    }

    [Theory]
    [InlineData(96.0)]
    [InlineData(120.0)]
    [InlineData(140.0)]
    public void A_steady_bass_and_chords_without_drums_give_the_tempo_from_the_mix(double bpm)
    {
        var beats = SyntheticDrums.Steady(bpm, 30);
        var grid = BeatGrid.Detect([], Band(beats, 30), Sr);
        Assert.True(Math.Abs(grid.Bpm - bpm) <= 0.01 * bpm, $"detected {grid.Bpm:0.00} bpm, expected {bpm} within 1 %");
        Assert.True(grid.IsUsable, $"confidence {grid.Confidence}");
        Assert.Equal(BeatSource.Mix, grid.Source);
        Assert.True(PhaseErrors(grid, beats, 2, 28)[^1] <= 25, "every beat within 25 ms (the onset of a plucked note peaks a little after it starts)");
    }

    [Fact]
    public void Drums_that_drop_out_for_eight_bars_keep_a_trusted_grid_through_the_gap()
    {
        var beats = SyntheticDrums.Steady(120, 56);
        var drums = SyntheticDrums.Silence(SyntheticDrums.Render(beats, 56, jitterMs: 4), 20, 36); // bars 11 to 18
        var band = Band(beats, 56);

        var alone = BeatGrid.Detect(drums, Sr);
        Assert.True(alone.TryBeatNear(30 * Sr, 0, out _, out _, out double without));
        Assert.True(without < BeatGrid.Usable, "the drums alone do not trust the middle of the break");

        var grid = BeatGrid.Detect(drums, band, Sr);
        Assert.Equal(BeatSource.Drums, grid.Source);
        Assert.Equal(120, grid.Bpm, 0.5);
        foreach (double at in new[] { 22.0, 26, 30, 34 })
        {
            Assert.True(grid.TryBeatNear((long)(at * Sr), 0, out double beat, out _, out double sure), $"a beat near {at} s");
            Assert.True(sure >= BeatGrid.Usable, $"at {at} s: confidence {sure}");
            double truth = beats.Select(t => t * Sr).MinBy(t => Math.Abs(t - beat));
            Assert.True(Math.Abs(beat - truth) <= 0.025 * Sr, $"at {at} s the beat is {(beat - truth) / Sr * 1000:0} ms off");
        }
        Assert.True(PhaseErrors(grid, beats, 2, 54)[^1] <= 25, "no beat doubled or lost where the drums stop and start");
        var intervals = grid.Beats.Skip(1).Select((b, i) => (b - grid.Beats[i]) / Sr).ToArray();
        Assert.All(intervals, d => Assert.InRange(d, 0.45, 0.55));
    }

    [Fact]
    public void Where_the_drums_hold_the_mix_changes_nothing()
    {
        var beats = SyntheticDrums.Steady(120, 30);
        var drums = SyntheticDrums.Render(beats, 30, jitterMs: 4);
        var offBeats = beats.Select(t => t + 0.25).ToArray(); // a bass on the "and" of every beat
        var grid = BeatGrid.Detect(drums, SyntheticDrums.Bass(offBeats, 30), Sr);
        var alone = BeatGrid.Detect(drums, Sr);
        Assert.Equal(alone.Beats, grid.Beats);
        Assert.Equal(alone.Bpm, grid.Bpm);
        Assert.Equal(BeatSource.Drums, grid.Source);
    }

    [Fact]
    public void Bass_on_the_off_beats_does_not_move_the_grid_in_a_drum_break()
    {
        var beats = SyntheticDrums.Steady(120, 56);
        var drums = SyntheticDrums.Silence(SyntheticDrums.Render(beats, 56, jitterMs: 4), 20, 36);
        var offBeats = beats.Select(t => t + 0.25).ToArray();
        var grid = BeatGrid.Detect(drums, Band(offBeats, 56), Sr);
        // In the break the grid is the drums' (carried on, on the beat), not the mix's half a beat later.
        foreach (double b in grid.Beats.Select(x => x / Sr).Where(x => x is > 21 and < 35))
            Assert.True(offBeats.Min(t => Math.Abs(t - b)) > 0.1, $"a beat at {b:0.000} s sits on the bass's off-beat");
    }

    [Fact]
    public void A_sustained_pad_gives_no_grid_and_does_not_fill_a_break()
    {
        for (int k = 0; k < 2; k++)
            Assert.False(BeatGrid.Detect([], SyntheticDrums.Pads(30, k), Sr).IsUsable, $"pads {k}");

        var beats = SyntheticDrums.Steady(120, 56);
        var drums = SyntheticDrums.Silence(SyntheticDrums.Render(beats, 56, jitterMs: 4), 20, 36);
        var grid = BeatGrid.Detect(drums, SyntheticDrums.Pads(56, 1), Sr);
        Assert.True(grid.TryBeatNear(30 * Sr, 0, out _, out _, out double sure));
        Assert.True(sure < BeatGrid.Usable, $"the middle of the break, over a pad: confidence {sure}");
    }

    [Fact]
    public void Rubato_chords_and_bass_without_drums_are_not_trusted()
    {
        for (int k = 0; k < 3; k++)
        {
            var rng = new Random(k + 5);
            var times = new List<double>();
            for (double t = 0.3; t < 30; t += 0.4 + rng.NextDouble() * 0.8) times.Add(t);
            var mix = SyntheticDrums.Mix(SyntheticDrums.Bass(times.ToArray(), 30), SyntheticDrums.Chords(times, 30, k));
            var grid = BeatGrid.Detect([], mix, Sr);
            Assert.True(grid.Confidence < BeatGrid.Usable, $"rubato {k}: confidence {grid.Confidence}");
        }
    }

    [Fact]
    public void Silence_everywhere_gives_no_grid()
    {
        var grid = BeatGrid.Detect(new float[20 * Sr], new float[20 * Sr], Sr);
        Assert.Empty(grid.Beats);
        Assert.False(grid.IsUsable);
    }
}
