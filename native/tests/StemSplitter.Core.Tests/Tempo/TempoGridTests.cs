using StemSplitter.Core.Player;
using StemSplitter.Core.Tempo;

namespace StemSplitter.Core.Tests.Tempo;

/// <summary>The grid in effect: a detected grid with the user's correction applied, and the bars counted on it.</summary>
public class TempoGridTests
{
    private const int Sr = 44100;
    private const double T = 22050; // a beat at 120 bpm

    /// <summary>A detected grid at 120 bpm: beats at <paramref name="phase"/> + k beats for each k in <paramref name="ks"/>.</summary>
    private static BeatGrid Detected(double phase, IEnumerable<int> ks, double strength = 1, double confidence = 1)
    {
        var beats = ks.Select(k => phase + k * T).ToArray();
        return new BeatGrid(120, confidence, beats, beats.Select(_ => strength).ToArray(), Sr);
    }

    private static BeatGrid Steady(double phase, int count) => Detected(phase, Enumerable.Range(0, count));

    [Fact]
    public void Uncorrected_the_grid_is_the_detected_one_with_a_bar_every_four_beats_from_the_first()
    {
        var detected = Steady(1000, 16);
        var g = TrackTempo.None.Apply(detected, 16 * (long)T + 2000, Sr);
        Assert.Equal(detected.Beats, g.Beats);
        Assert.Same(detected, g.AsBeatGrid());
        Assert.Equal(120, g.Bpm);
        Assert.Equal(new[] { 0, 4, 8, 12 }, g.Bars);
        Assert.Equal(0, g.BarStartIndex);
        Assert.False(g.Corrected);
        Assert.Equal(BeatSource.Drums, g.DetectedFrom);
    }

    [Fact]
    public void Double_puts_a_beat_midway_between_each_pair_but_not_across_a_gap()
    {
        // Two stretches: beats 0..7, then a gap of 4 beats, then beats 12..19.
        var detected = Detected(0, Enumerable.Range(0, 8).Concat(Enumerable.Range(12, 8)));
        var g = new TrackTempo(Factor: 2).Apply(detected, 0, Sr);
        Assert.Equal(240, g.Bpm);
        Assert.Equal(15 + 15, g.Beats.Count);
        Assert.Equal(T / 2, g.Beats[1], 6);
        Assert.Equal(7 * T, g.Beats[14], 6);
        Assert.Equal(12 * T, g.Beats[15], 6); // nothing inserted in the gap
        Assert.Equal(1, g.AsBeatGrid()!.Strength[1]);
    }

    [Fact]
    public void Half_keeps_every_other_beat_and_the_half_kept_follows_the_bar_start()
    {
        var detected = Steady(0, 16);
        var even = new TrackTempo(Factor: 0.5).Apply(detected, 0, Sr);
        Assert.Equal(60, even.Bpm);
        Assert.Equal(Enumerable.Range(0, 8).Select(k => 2 * k * T), even.Beats);

        var odd = new TrackTempo(Factor: 0.5, BarStartSeconds: 3 * T / Sr).Apply(detected, 0, Sr);
        Assert.Equal(Enumerable.Range(0, 8).Select(k => (2 * k + 1) * T), odd.Beats);
        Assert.Equal(3 * T, odd.Beats[odd.BarStartIndex]);
        Assert.True(odd.IsBarStart(odd.BarStartIndex));
    }

    [Fact]
    public void A_manual_tempo_with_an_anchor_builds_a_steady_grid_across_the_whole_track()
    {
        long length = 10 * Sr;
        double anchor = 3.1; // seconds
        var g = new TrackTempo(Bpm: 100, AnchorSeconds: anchor).Apply(Steady(0, 4), length, Sr);
        double period = 60.0 * Sr / 100;
        Assert.True(g.Manual);
        Assert.Equal(100, g.Bpm);
        Assert.InRange(g.Beats[0], 0, period);
        Assert.InRange(g.Beats[^1], length - period, length);
        Assert.All(g.Beats.Zip(g.Beats.Skip(1)), p => Assert.Equal(period, p.Second - p.First, 6));
        int at = g.NearestBeat(anchor * Sr);
        Assert.Equal(anchor * Sr, g.Beats[at], 6);
        Assert.True(g.IsBarStart(at)); // a manual grid's bars count from its anchor
        Assert.Equal(at, g.BarStartIndex);
        Assert.Equal(new SampleSpan(0, length), g.Usable.Single());
        Assert.True(g.IsTrustedAt(9.9 * Sr));
    }

    [Fact]
    public void A_manual_tempo_without_an_anchor_has_a_tempo_and_no_beats()
    {
        var g = new TrackTempo(Bpm: 96.5).Apply(Steady(0, 8), 8 * (long)T, Sr);
        Assert.True(g.HasTempo);
        Assert.Equal(96.5, g.Bpm);
        Assert.Empty(g.Beats);
        Assert.Null(g.AsBeatGrid());
    }

    [Fact]
    public void Nudge_moves_every_beat_by_the_same_amount_and_stops_at_half_a_beat()
    {
        var detected = Steady(5000, 8);
        var g = new TrackTempo(NudgeMs: 20).Apply(detected, 0, Sr);
        Assert.Equal(20, g.NudgeMs);
        Assert.All(detected.Beats.Zip(g.Beats), p => Assert.Equal(p.First + 0.020 * Sr, p.Second, 6));

        var far = new TrackTempo(NudgeMs: -900).Apply(detected, 0, Sr);
        Assert.Equal(-250, far.NudgeMs); // half of a 500 ms beat
        Assert.Equal(-250, TrackTempo.ClampNudge(-900, T, Sr));
        Assert.Equal(1000, TrackTempo.ClampNudge(5000, 0, Sr));
    }

    [Fact]
    public void A_nudge_before_the_start_drops_that_beat_and_the_bars_follow_the_next()
    {
        var g = new TrackTempo(NudgeMs: -100).Apply(Steady(1000, 8), 0, Sr);
        Assert.Equal(T + 1000 - 0.1 * Sr, g.Beats[0], 6); // the first beat moved before 0
        Assert.True(g.IsBarStart(0));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(6)]
    public void A_gap_restarts_the_bars_unless_a_bar_start_is_set_then_they_count_across_it(int beatsPerBar)
    {
        // Beats 0..9, a gap of 5 beats, then 15..29.
        var detected = Detected(0, Enumerable.Range(0, 10).Concat(Enumerable.Range(15, 15)));
        var restart = new TrackTempo(BeatsPerBar: beatsPerBar).Apply(detected, 0, Sr);
        int second = restart.NearestBeat(15 * T);
        Assert.True(restart.IsBarStart(second)); // the stretch's first beat starts a bar
        Assert.True(restart.IsBarStart(0));

        // A bar starting on beat 1: counted on both sides by whole beats, across the gap too.
        var counted = new TrackTempo(BeatsPerBar: beatsPerBar, BarStartSeconds: T / Sr).Apply(detected, 0, Sr);
        for (int i = 0; i < counted.Beats.Count; i++)
        {
            int k = (int)Math.Round(counted.Beats[i] / T);
            Assert.Equal(((k - 1) % beatsPerBar + beatsPerBar) % beatsPerBar == 0, counted.IsBarStart(i));
        }
    }

    [Fact]
    public void Bar_start_in_the_middle_numbers_the_bars_before_it()
    {
        var g = new TrackTempo(BarStartSeconds: 10 * T / Sr).Apply(Steady(0, 20), 0, Sr);
        Assert.Equal(new[] { 2, 6, 10, 14, 18 }, g.Bars);
        Assert.Equal(10, g.BarStartIndex);
    }

    [Fact]
    public void Lookups_find_the_beat_and_bar_at_before_and_nearest_a_point()
    {
        var g = TrackTempo.None.Apply(Steady(0, 12), 0, Sr);
        Assert.Equal(-1, g.BeatAtOrBefore(-1));
        Assert.Equal(0, g.BeatAtOrBefore(0));
        Assert.Equal(2, g.BeatAtOrBefore(2.9 * T));
        Assert.Equal(3, g.NearestBeat(2.6 * T));
        Assert.Equal(2, g.NearestBeat(2.4 * T));
        Assert.Equal(4, g.NearestBar(5.9 * T));
        Assert.Equal(8, g.NearestBar(6.1 * T));
        Assert.Equal(0, g.BarIndexAt(3.9 * T));
        Assert.Equal(1, g.BarIndexAt(4 * T));
        Assert.Equal(2, g.BarIndexAt(100 * T));
        Assert.Equal(-1, g.BarIndexAt(-5));
        Assert.Equal(2, g.BeatInBar(6));
    }

    [Fact]
    public void Only_trusted_stretches_are_usable_and_an_unsure_grid_has_none()
    {
        var strengths = Enumerable.Range(0, 30).Select(k => k is >= 10 and < 20 ? 0.05 : 1.0).ToArray();
        var beats = Enumerable.Range(0, 30).Select(k => k * T).ToArray();
        var patchy = new BeatGrid(120, 0.8, beats, strengths, Sr);
        var g = TrackTempo.None.Apply(patchy, 0, Sr);
        Assert.Equal(2, g.Usable.Count);
        Assert.True(g.IsTrustedAt(2 * T));
        Assert.False(g.IsTrustedAt(15 * T));
        Assert.True(g.IsTrustedAt(27 * T));

        var unsure = TrackTempo.None.Apply(Steady(0, 10) with { Confidence = 0.2 }, 0, Sr);
        Assert.Empty(unsure.Usable);
        Assert.False(unsure.HasTempo);
    }

    [Fact]
    public void Same_as_is_true_only_when_beats_bars_and_trust_match()
    {
        var detected = Steady(0, 8);
        Assert.True(TrackTempo.None.Apply(detected, 0, Sr).SameAs(TrackTempo.None.Apply(Steady(0, 8), 0, Sr)));
        Assert.False(TrackTempo.None.Apply(detected, 0, Sr).SameAs(new TrackTempo(BeatsPerBar: 3).Apply(detected, 0, Sr)));
        Assert.False(TrackTempo.None.Apply(detected, 0, Sr).SameAs(new TrackTempo(NudgeMs: 10).Apply(detected, 0, Sr)));
    }

    [Fact]
    public void A_corrected_grid_hands_the_count_in_its_own_beats()
    {
        var g = new TrackTempo(Bpm: 120, AnchorSeconds: 0.25).Apply(null, 4 * Sr, Sr);
        var beats = g.AsBeatGrid()!;
        Assert.True(beats.IsUsable);
        Assert.True(beats.TryBeatNear(Sr, 0.08 * Sr, out double beat, out double period, out double sure));
        Assert.Equal(1.25 * Sr, beat, 6);
        Assert.Equal(T, period, 6);
        Assert.Equal(1, sure);
    }

    [Fact]
    public void Trusted_beat_near_skips_unsure_beats_and_respects_the_distance()
    {
        var strengths = new[] { 1.0, 0.1, 1.0, 1.0 };
        var beats = new[] { 0, T, 2 * T, 3 * T };
        var grid = new BeatGrid(120, 0.9, beats, strengths, Sr);
        Assert.Equal(2 * T, TrackTempo.TrustedBeatNear(grid, 1.1 * T));
        Assert.Equal(0, TrackTempo.TrustedBeatNear(grid, 0.9 * T));
        Assert.Null(TrackTempo.TrustedBeatNear(grid, 1.1 * T, maxDistance: 0.5 * T));
        Assert.Null(TrackTempo.TrustedBeatNear(grid with { Confidence = 0.1 }, T));
    }

    [Fact]
    public void Taps_along_with_the_song_give_the_phase_and_a_seek_between_them_ends_the_run()
    {
        var t0 = DateTimeOffset.UnixEpoch;
        // Taps at 120 bpm, each 10 ms either side of the beats at 1.0, 1.5, 2.0, 2.5 s of the song.
        var taps = new List<(DateTimeOffset, double?)>
        {
            (t0, 1.01), (t0.AddSeconds(0.48), 1.49), (t0.AddSeconds(1.0), 2.01), (t0.AddSeconds(1.48), 2.49),
        };
        double anchor = TapTempo.AnchorOf(taps, 120, 1)!.Value;
        Assert.Equal(0, Math.IEEERemainder(anchor, 0.5), 3);

        // At half speed the song moves half as far between taps.
        var slow = new List<(DateTimeOffset, double?)> { (t0, 1.0), (t0.AddSeconds(1), 1.5), (t0.AddSeconds(2), 2.0) };
        Assert.Equal(2.0, TapTempo.AnchorOf(slow, 120, 0.5)!.Value, 6);

        // A seek before the last tap: only the last one is in the run, so there is no phase.
        var seek = new List<(DateTimeOffset, double?)> { (t0, 1.0), (t0.AddSeconds(0.5), 1.5), (t0.AddSeconds(1), 40.0) };
        Assert.Null(TapTempo.AnchorOf(seek, 120, 1));
        // Paused taps carry no position.
        Assert.Null(TapTempo.AnchorOf([(t0, null), (t0.AddSeconds(0.5), null)], 120, 1));
    }
}
