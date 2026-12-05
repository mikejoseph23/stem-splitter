using StemSplitter.Core.Player;
using StemSplitter.Core.Tempo;

namespace StemSplitter.Core.Tests.Tempo;

/// <summary>Where a count-in play starts and how long its clicks run, from the tapped tempo and the detected grid.</summary>
public class CountInPlanTests
{
    private const int Sr = 44100;
    private const long T = 22050; // a beat at 120 bpm

    /// <summary>A confident 120 bpm grid whose beats fall on <paramref name="phase"/> + k beats.</summary>
    private static BeatGrid Grid(double phase, double confidence = 1, int count = 200)
    {
        var beats = Enumerable.Range(0, count).Select(k => phase + k * (double)T).ToArray();
        return new BeatGrid(120, confidence, beats, beats.Select(_ => confidence).ToArray(), Sr);
    }

    [Fact]
    public void A_tapped_tempo_without_a_grid_counts_in_from_the_playhead()
    {
        var plan = CountInMath.Plan(100_000, 4, 120, null, Sr, 1, 0);
        Assert.Equal(new CountInPlan(100_000, T, 4 * T, 4), plan);
        Assert.False(plan.PreRoll);
    }

    [Fact]
    public void On_the_grid_the_clicks_are_the_songs_beats_and_the_music_comes_in_as_a_pickup()
    {
        // The playhead is 5000 samples before a beat: the music starts 5000 samples before the click after the last one,
        // so that beat of the song lands exactly where that click would.
        long pos = 10 * T - 5000;
        var plan = CountInMath.Plan(pos, 4, null, Grid(0), Sr, 1, 0);
        Assert.Equal(pos, plan.Start);
        Assert.Equal(T, plan.BeatFrames);
        Assert.Equal(4 * T - 5000, plan.LeadFrames);
        Assert.Equal(4, plan.Beats);
        Assert.Equal(4 * T, plan.LeadFrames + (10 * T - pos)); // the song's beat sits on the fifth click
    }

    [Fact]
    public void Just_after_a_beat_the_play_starts_from_that_beat()
    {
        long beat = 10 * T + 300;
        var plan = CountInMath.Plan(beat + 900, 2, null, Grid(300), Sr, 1, 0);
        Assert.Equal(beat, plan.Start);
        Assert.Equal(2 * T, plan.LeadFrames);
    }

    [Fact]
    public void A_tapped_tempo_on_a_detected_grid_keeps_the_grids_phase()
    {
        long pos = 20 * T - 4000;
        var plan = CountInMath.Plan(pos, 2, 125, Grid(0), Sr, 1, 0);
        long tapped = (long)Math.Round(60.0 * Sr / 125);
        Assert.Equal(tapped, plan.BeatFrames);
        Assert.Equal(2 * tapped - 4000, plan.LeadFrames);
    }

    [Theory]
    [InlineData(1.0, 88200)]
    [InlineData(0.5, 44100)] // two seconds heard at half speed are one second of the song
    public void Without_a_tempo_play_starts_two_seconds_early_with_no_clicks(double speed, long back)
    {
        long pos = 500_000;
        foreach (var grid in new BeatGrid?[] { null, Grid(0, confidence: 0.2), BeatGrid.None(Sr) })
        {
            var plan = CountInMath.Plan(pos, 4, null, grid, Sr, speed, 0);
            Assert.True(plan.PreRoll);
            Assert.Equal(pos - back, plan.Start);
            Assert.Equal(0, plan.LeadFrames);
        }
    }

    [Fact]
    public void The_pre_roll_never_reaches_before_the_track_or_into_audio_not_separated_yet()
    {
        Assert.Equal(0, CountInMath.Plan(30_000, 4, null, null, Sr, 1, 0).Start);
        Assert.Equal(400_000, CountInMath.Plan(420_000, 4, null, null, Sr, 1, 400_000).Start);
        Assert.Equal(420_000, CountInMath.Plan(420_000, 4, null, null, Sr, 1, 500_000).Start); // the playhead's own chunk is not ready
    }

    [Fact]
    public void Where_the_grid_is_unsure_a_tapped_tempo_still_counts_in_from_the_playhead()
    {
        var plan = CountInMath.Plan(300_000, 2, 100, Grid(0, confidence: 0.1), Sr, 1, 0);
        Assert.Equal(300_000, plan.Start);
        Assert.Equal(2 * 26460, plan.LeadFrames);
    }
}
