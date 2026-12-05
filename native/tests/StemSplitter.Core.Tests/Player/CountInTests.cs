#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Player;
using StemSplitter.Core.Settings;

namespace StemSplitter.Core.Tests;

public class CountInMathTests
{
    private const int Sr = 44100;

    [Theory]
    [InlineData(120.0, 22050)]
    [InlineData(60.0, 44100)]
    [InlineData(300.0, 8820)]
    [InlineData(97.5, 27138)]
    public void A_beat_is_a_whole_number_of_frames_at_the_tempo(double bpm, long frames) =>
        Assert.Equal(frames, CountInMath.BeatFrames(bpm, Sr));

    [Fact]
    public void The_lead_is_the_beats_times_the_beat_so_the_music_starts_on_that_frame()
    {
        long beat = CountInMath.BeatFrames(120, Sr);
        Assert.Equal(4 * beat, CountInMath.LeadFrames(4, 120, Sr));
        Assert.Equal(88200, CountInMath.LeadFrames(4, 120, Sr)); // one bar at 120 is two seconds
        Assert.Equal(8 * 29400, CountInMath.LeadFrames(8, 90, Sr));
    }

    [Fact]
    public void The_beat_counts_up_to_the_last_click_then_is_zero()
    {
        const long beat = 1000;
        Assert.Equal(1, CountInMath.BeatAt(-50, beat, 4));
        Assert.Equal(1, CountInMath.BeatAt(0, beat, 4));
        Assert.Equal(1, CountInMath.BeatAt(999, beat, 4));
        Assert.Equal(2, CountInMath.BeatAt(1000, beat, 4));
        Assert.Equal(4, CountInMath.BeatAt(3999, beat, 4));
        Assert.Equal(0, CountInMath.BeatAt(4000, beat, 4)); // the music has started
        Assert.Equal(0, CountInMath.BeatAt(9000, beat, 4));
    }

    [Fact]
    public void Ticks_sit_on_the_beat_the_first_is_louder_and_nothing_sounds_between()
    {
        const long beat = 22050;
        Assert.Equal(0f, CountInMath.Click(0, beat, Sr)); // the sine starts at zero, so there is no pop
        float Peak(long from) => Enumerable.Range(0, 400).Max(i => Math.Abs(CountInMath.Click(from + i, beat, Sr)));
        Assert.True(Peak(0) > Peak(beat));                 // the accent
        Assert.True(Peak(beat) > 0.1f);
        Assert.Equal(Peak(beat), Peak(2 * beat), 3);       // the other beats are alike
        Assert.Equal(0f, CountInMath.Click(beat - 1, beat, Sr));
        Assert.Equal(0f, CountInMath.Click(beat / 2, beat, Sr));
        Assert.Equal(0f, CountInMath.Click(-1, beat, Sr));
        Assert.All(Enumerable.Range(0, (int)(beat * 3)), i => Assert.InRange(CountInMath.Click(i, beat, Sr), -1f, 1f));
    }

    [Fact]
    public void Tempos_are_valid_between_30_and_300()
    {
        Assert.True(CountInMath.IsValidBpm(30));
        Assert.True(CountInMath.IsValidBpm(300));
        Assert.False(CountInMath.IsValidBpm(29.9));
        Assert.False(CountInMath.IsValidBpm(300.1));
        Assert.False(CountInMath.IsValidBpm(double.NaN));
    }
}

public class TapTempoTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset At(double seconds) => T0.AddSeconds(seconds);

    [Fact]
    public void The_first_tap_gives_no_tempo_and_the_second_gives_the_interval()
    {
        var tap = new TapTempo();
        Assert.Equal((null, 1), tap.Tap(At(0)));
        Assert.Equal((120.0, 2), tap.Tap(At(0.5)));
    }

    [Fact]
    public void The_tempo_is_the_average_of_the_intervals_so_a_wobble_evens_out()
    {
        var tap = new TapTempo();
        foreach (double t in new[] { 0, 0.52, 0.98, 1.52, 2.0 }) tap.Tap(At(t));
        var (bpm, taps) = tap.Tap(At(2.5)); // five intervals over 2.5 s
        Assert.Equal(6, taps);
        Assert.Equal(120.0, bpm);
    }

    [Fact]
    public void Only_the_last_eight_taps_count_so_the_tempo_follows_a_player_who_speeds_up()
    {
        var tap = new TapTempo();
        for (int i = 0; i < 6; i++) tap.Tap(At(i * 1.0)); // 60 bpm
        double? bpm = null;
        for (int i = 1; i <= 12; i++) bpm = tap.Tap(At(5 + i * 0.5)).Bpm; // then 120 bpm
        Assert.Equal(120.0, bpm);
    }

    [Fact]
    public void A_pause_longer_than_two_seconds_starts_over()
    {
        var tap = new TapTempo();
        tap.Tap(At(0));
        tap.Tap(At(0.5));
        var (bpm, taps) = tap.Tap(At(10));
        Assert.Null(bpm);
        Assert.Equal(1, taps);
        Assert.Equal((100.0, 2), tap.Tap(At(10.6)));
    }

    [Fact]
    public void A_bounce_closer_than_a_300_bpm_beat_is_ignored()
    {
        var tap = new TapTempo();
        tap.Tap(At(0));
        tap.Tap(At(0.5));
        Assert.Equal((120.0, 2), tap.Tap(At(0.55)));
        Assert.Equal((120.0, 3), tap.Tap(At(1.0)));
    }

    [Fact]
    public void The_tempo_stays_between_30_and_300()
    {
        var slow = new TapTempo();
        slow.Tap(At(0));
        Assert.Equal(30.0, slow.Tap(At(1.99)).Bpm!.Value, 0); // just over 30 bpm
        var fast = new TapTempo();
        fast.Tap(At(0));
        Assert.Equal(300.0, fast.Tap(At(0.2)).Bpm);
    }
}

public class PlayerCountInTests
{
    private const int Sr = PlayerRig.SampleRate;
    private const long Beat300 = 8820; // a beat at 300 bpm

    private static double S(long sample) => (double)sample / Sr;

    private static void Setup(PlayerRig rig, int beats = 2, double bpm = 300) => rig.Player.SetCountIn(true, beats, bpm, null);

    [Fact]
    public async Task Play_counts_in_then_starts_the_music_on_the_beat_after_the_last_click()
    {
        using var rig = new PlayerRig();
        var (_, seed) = await rig.LoadAsync(60, 4000);
        rig.Jobs.WaitIdle();
        Setup(rig, beats: 2);
        long lead = 2 * Beat300;

        rig.Player.Play();
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);
        Assert.Equal(1, rig.Now.CountIn!.Beat);
        rig.Tick(Beat300 - 1);
        Assert.Equal(1, rig.Now.CountIn!.Beat);
        Assert.Equal(0, rig.Now.PositionSamples);
        rig.Tick(1);
        Assert.Equal(2, rig.Now.CountIn!.Beat);
        rig.Tick(Beat300 - 1);
        Assert.Equal(2, rig.Now.CountIn!.Beat);
        Assert.Equal(0, rig.Now.PositionSamples);
        rig.Tick(1); // the count-in is over: the music starts here
        Assert.Equal(0, rig.Now.CountIn!.Beat);
        Assert.Equal(0, rig.Now.PositionSamples);
        rig.Tick(1500);
        Assert.Equal(1500, rig.Now.PositionSamples);

        var tap = rig.ReadTap();
        Assert.Equal((lead + 1500) * 2, tap.Length);
        for (long f = 0; f < lead; f++)
        {
            float click = CountInMath.Click(f, Beat300, Sr) * StemPlayer.ClickGain;
            Assert.True(Math.Abs(tap[f * 2] - click) < 1e-6 && Math.Abs(tap[f * 2 + 1] - click) < 1e-6, $"click frame {f}");
        }
        PlayerRig.AssertAudio(PlayerRig.Expected(seed, 0, 1500), tap[(int)(lead * 2)..], "the music right after the clicks");
        Assert.Equal(0, rig.Player.Underruns);
    }

    [Fact]
    public async Task The_click_rides_on_its_own_channel_so_no_fader_mute_or_solo_moves_it()
    {
        using var rig = new PlayerRig();
        var (track, _) = await rig.LoadAsync(61, 4000);
        rig.Jobs.WaitIdle();
        Setup(rig, beats: 1);
        rig.Player.SetStemMute("drums", true);
        rig.Player.SetStemSolo("bass", true);
        rig.Player.Play();
        rig.Tick(Beat300);
        var tap = rig.ReadTap();
        Assert.Equal(Beat300 * 2, tap.Length);
        Assert.Contains(tap, v => Math.Abs(v) > 0.1f); // the tick is heard, solo and mute or not
        Assert.Equal(track.Sources.Count + 1, rig.Audio.OpenConfig!.StemCount); // one extra channel after the stems
    }

    [Fact]
    public async Task With_the_count_in_off_play_starts_the_music_at_once()
    {
        using var rig = new PlayerRig();
        var (_, seed) = await rig.LoadAsync(62, 4000);
        rig.Jobs.WaitIdle();
        Assert.False(rig.Now.CountIn!.On);
        rig.Player.Play();
        rig.Tick(1000);
        Assert.Equal(1000, rig.Now.PositionSamples);
        Assert.Equal(0, rig.Now.CountIn!.Beat);
        PlayerRig.AssertAudio(PlayerRig.Expected(seed, 0, 1000), rig.ReadTap(), "no click");
    }

    [Fact]
    public async Task The_count_in_length_is_beats_times_the_beat_wherever_the_track_is()
    {
        using var rig = new PlayerRig();
        await rig.LoadAsync(63, 100_000);
        rig.Jobs.WaitIdle();
        rig.Player.SetCountIn(true, 4, 120, null);
        Assert.Equal(120, rig.Now.CountIn!.Bpm);
        rig.Player.Seek(S(50_000));
        rig.Player.Play();
        for (int i = 0; i < 8; i++) rig.Tick(11_000 - (i == 7 ? 20 : 0)); // the feeder tops the queue up on each step: step in small pieces, a few frames clear of the edge
        Assert.Equal(4, rig.Now.CountIn!.Beat);
        Assert.Equal(50_000, rig.Now.PositionSamples);
        rig.Tick(240);
        Assert.Equal(0, rig.Now.CountIn!.Beat);
        Assert.InRange(rig.Now.PositionSamples, 50_010, 50_040); // about 20 frames of music
    }

    [Fact]
    public async Task Pause_during_the_count_in_stays_at_the_playhead_and_play_counts_in_again()
    {
        using var rig = new PlayerRig();
        await rig.LoadAsync(64, 4000);
        rig.Jobs.WaitIdle();
        Setup(rig, beats: 2);
        rig.Player.Play();
        rig.Tick(Beat300 + 100);
        Assert.Equal(2, rig.Now.CountIn!.Beat);
        rig.Player.Pause();
        Assert.Equal(PlayerStatus.Paused, rig.Now.Status);
        Assert.Equal(0, rig.Now.CountIn!.Beat);
        Assert.Equal(0, rig.Now.PositionSamples);
        rig.Player.Play();
        Assert.Equal(1, rig.Now.CountIn!.Beat);
        rig.Tick(2 * Beat300);
        Assert.Equal(0, rig.Now.CountIn!.Beat);
    }

    [Fact]
    public async Task A_seek_while_playing_does_not_count_in()
    {
        using var rig = new PlayerRig();
        await rig.LoadAsync(65, 4000);
        rig.Jobs.WaitIdle();
        Setup(rig, beats: 1);
        rig.Player.Play();
        rig.Tick(Beat300);
        rig.Player.Seek(S(2000));
        Assert.Equal(0, rig.Now.CountIn!.Beat);
        rig.Tick(300);
        Assert.Equal(2300, rig.Now.PositionSamples);
    }

    [Fact]
    public async Task With_a_loop_on_play_starts_from_the_loops_start_and_the_loop_wraps_without_clicks()
    {
        using var rig = new PlayerRig();
        var (_, seed) = await rig.LoadAsync(66, 5000);
        rig.Jobs.WaitIdle();
        rig.Player.SetLoop(S(1000), S(2000));
        rig.Player.Seek(S(1600));
        rig.Player.SetCountIn(true, 1, 300, true);

        rig.Player.Play();
        rig.Tick(Beat300);
        Assert.Equal(1000, rig.Now.PositionSamples); // from the loop's start
        rig.ReadTap();
        rig.Tick(1500); // to the end at 2000, wrapped, 500 into the second pass
        Assert.Equal(1500, rig.Now.PositionSamples);
        Assert.Equal(0, rig.Now.CountIn!.Beat); // a wrap is not a new count-in
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);
        var tap = rig.ReadTap();
        Assert.Equal(1500 * 2, tap.Length);
        PlayerRig.AssertAudio(PlayerRig.Expected(seed, 1000, 500), tap[(1000 * 2)..], "the pass after the wrap");
    }

    [Fact]
    public async Task With_the_option_off_or_the_playhead_outside_the_loop_play_starts_where_it_is()
    {
        using var rig = new PlayerRig();
        await rig.LoadAsync(67, 5000);
        rig.Jobs.WaitIdle();
        rig.Player.SetLoop(S(1000), S(2000));
        rig.Player.Seek(S(1600));
        rig.Player.SetCountIn(true, 1, 300, false);
        rig.Player.Play();
        rig.Tick(Beat300);
        Assert.Equal(1600, rig.Now.PositionSamples);
        rig.Player.Pause();

        rig.Player.SetCountIn(null, null, null, true);
        rig.Player.Seek(S(500)); // before the loop: a run-up, not the loop's start
        rig.Player.Play();
        rig.Tick(Beat300 + 100);
        Assert.Equal(600, rig.Now.PositionSamples);
    }

    [Fact]
    public async Task Changing_the_loop_during_the_count_in_keeps_the_clicks_going()
    {
        using var rig = new PlayerRig();
        await rig.LoadAsync(68, 5000);
        rig.Jobs.WaitIdle();
        Setup(rig, beats: 2);
        rig.Player.Play();
        rig.Tick(Beat300 / 2);
        rig.Player.SetLoop(S(100), S(300)); // the playhead (0) is before the loop: a run-up into it
        Assert.Equal(1, rig.Now.CountIn!.Beat);
        rig.Tick(2 * Beat300 - Beat300 / 2 + 150);
        Assert.Equal(0, rig.Now.CountIn!.Beat);
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);
        Assert.Equal(150, rig.Now.PositionSamples); // 150 frames of music after the clicks, inside the loop
    }

    [Fact]
    public async Task The_clicks_play_while_the_first_chunk_is_still_separating()
    {
        using var rig = new PlayerRig(startJobs: false);
        await rig.LoadAsync(69, 4000);
        Setup(rig, beats: 1);
        rig.Player.Play();
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);
        rig.Tick(Beat300 - 1);
        Assert.Equal(1, rig.Now.CountIn!.Beat);
    }

    [Fact]
    public async Task A_tapped_tempo_is_kept_per_track_in_the_settings_file_and_a_new_track_has_none()
    {
        using var rig = new PlayerRig();
        var (first, _) = await rig.LoadAsync(70, 3000);
        rig.Jobs.WaitIdle();
        rig.Player.SetCountIn(null, null, 96.5, null);
        Assert.Equal(96.5, rig.Now.CountIn!.Bpm);
        Assert.Equal(TempoSource.Tapped, rig.Now.CountIn!.Source);
        Assert.Equal(96.5, rig.Settings.TrackTempo(first.Id));
        Assert.Equal(CountInMath.DefaultBpm, rig.Settings.CountInBpm); // the default is not touched while a track is open

        await rig.LoadAsync(71, 3000);
        Assert.Equal(TempoSource.None, rig.Now.CountIn!.Source); // no detector here: nothing detected, so a pre-roll
        await rig.Player.LoadTrackAsync(first.Id);
        Assert.Equal(96.5, rig.Now.CountIn!.Bpm);
        Assert.Equal(TempoSource.Tapped, rig.Now.CountIn!.Source);

        rig.Settings.Flush();
        using var reread = new SettingsStore(rig.Paths);
        Assert.Equal(96.5, reread.TrackTempo(first.Id));
    }

    [Fact]
    public async Task Settings_are_validated_and_saved()
    {
        using var rig = new PlayerRig();
        await rig.LoadAsync(72, 3000);
        Assert.Throws<PlayerRefusedException>(() => rig.Player.SetCountIn(null, null, 29, null));
        Assert.Throws<PlayerRefusedException>(() => rig.Player.SetCountIn(null, null, 301, null));
        Assert.Throws<PlayerRefusedException>(() => rig.Player.SetCountIn(null, 0, null, null));
        Assert.Throws<PlayerRefusedException>(() => rig.Player.SetCountIn(null, 17, null, null));
        rig.Player.SetCountIn(true, 8, 140.04, false);
        Assert.Equal(new PlayerCountIn(true, 8, 140, false, 0, TempoSource.Tapped), rig.Now.CountIn);
        Assert.True(rig.Settings.CountInOn);
        Assert.Equal(8, rig.Settings.CountInBeats);
        Assert.False(rig.Settings.CountInFromLoopStart);
    }

    [Fact]
    public async Task A_live_session_has_no_count_in()
    {
        using var rig = new PlayerRig();
        await rig.LoadAsync(73, 3000);
        rig.Player.SetLive(new PlayerLive("Music", 4, false));
        Assert.Null(rig.Now.CountIn);
        var ex = Assert.Throws<PlayerRefusedException>(() => rig.Player.SetCountIn(true, null, null, null));
        Assert.Equal(StemPlayer.CountInNotLive, ex.Message);
    }
}
