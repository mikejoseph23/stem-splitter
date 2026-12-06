using StemSplitter.Core.Tempo;

namespace StemSplitter.Core.Tests.Tempo;

/// <summary>
/// Where there is no pulse, neither the drums nor the fallback to the mix may return a grid the count-in or a loop would
/// trust: rubato (hits at irregular intervals), a pad, noise and silence, alone and together. Loops snap to a usable grid,
/// so a false positive costs more than a miss. <see cref="FallbackDetectionTests"/> holds the positive cases and the
/// pad, rubato and silence cases without drums.
/// </summary>
public class FallbackNegativeTests
{
    private const int Sr = SyntheticDrums.Sr;

    /// <summary>Hit times with gaps between 0.4 s and 1.2 s (about 75 to 150 bpm, never steady).</summary>
    private static double[] Rubato(int seed, double seconds)
    {
        var rng = new Random(seed);
        var times = new List<double>();
        for (double t = 0.3; t < seconds - 0.1; t += 0.4 + rng.NextDouble() * 0.8) times.Add(t);
        return times.ToArray();
    }

    [Fact]
    public void Drums_played_in_rubato_are_not_trusted_and_the_mix_does_not_rescue_them()
    {
        for (int seed = 1; seed <= 3; seed++)
        {
            var drumTimes = Rubato(seed, 30);
            var drums = SyntheticDrums.Render(drumTimes, 30, seed: seed);
            var alone = BeatGrid.Detect(drums, Sr);
            Assert.False(alone.IsUsable, $"rubato drums {seed}: confidence {alone.Confidence}");

            // The rest of the band plays as loosely, so the mix has no pulse either.
            var bandTimes = Rubato(seed + 10, 30);
            var mix = SyntheticDrums.Mix(SyntheticDrums.Bass(bandTimes, 30), SyntheticDrums.Chords(bandTimes, 30, seed));
            var grid = BeatGrid.Detect(drums, mix, Sr);
            Assert.False(grid.IsUsable, $"rubato drums and band {seed}: confidence {grid.Confidence} from {grid.Source}");
        }
    }

    [Theory]
    [InlineData(0.02)]
    [InlineData(0.1)]
    [InlineData(0.4)]
    public void Noise_gives_no_grid_as_drums_as_the_mix_or_both(double level)
    {
        var drums = SyntheticDrums.Noise(30, level, seed: 3);
        var mix = SyntheticDrums.Noise(30, level, seed: 4);
        Assert.False(BeatGrid.Detect(drums, Sr).IsUsable, "noise as the drums");
        Assert.False(BeatGrid.Detect([], mix, Sr).IsUsable, "noise as the mix, no drums");
        var both = BeatGrid.Detect(drums, mix, Sr);
        Assert.False(both.IsUsable, $"noise as both: confidence {both.Confidence} from {both.Source}");
    }

    [Fact]
    public void Silent_drums_over_a_pad_or_noise_or_nothing_give_no_grid()
    {
        var silent = new float[30 * Sr];
        foreach (var (name, mix) in new[]
        {
            ("a pad", SyntheticDrums.Pads(30, 2)),
            ("noise", SyntheticDrums.Noise(30, 0.1, seed: 9)),
            ("silence", new float[30 * Sr]),
        })
        {
            var grid = BeatGrid.Detect(silent, mix, Sr);
            Assert.False(grid.IsUsable, $"silent drums over {name}: confidence {grid.Confidence} from {grid.Source}");
        }
    }

    [Fact]
    public void Noise_laid_over_a_steady_beat_does_not_take_the_grid_away_from_the_drums()
    {
        var beats = SyntheticDrums.Steady(120, 30);
        var drums = SyntheticDrums.Render(beats, 30, jitterMs: 4);
        var noisy = SyntheticDrums.Mix(drums, SyntheticDrums.Noise(30, 0.02, seed: 5));
        var grid = BeatGrid.Detect(noisy, SyntheticDrums.Noise(30, 0.05, seed: 6), Sr);
        Assert.True(grid.IsUsable, $"confidence {grid.Confidence}");
        Assert.Equal(BeatSource.Drums, grid.Source);
        Assert.Equal(120, grid.Bpm, 1);
    }
}
