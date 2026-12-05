#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;

namespace StemSplitter.Core.Tests;

/// <summary>The speed rules and the playhead in source time at any speed.</summary>
public class PlayerSpeedTests
{
    private const int Sr = PlayerRig.SampleRate;

    [Theory]
    [InlineData(0.5, 0.5)]
    [InlineData(0.42, 0.5)]
    [InlineData(0.77, 0.75)]
    [InlineData(0.78, 0.8)]
    [InlineData(1.0, 1.0)]
    [InlineData(1.4, 1.25)]
    [InlineData(double.NaN, 1.0)]
    public void Speeds_snap_to_5_percent_steps_within_the_range(double asked, double expected) =>
        Assert.Equal(expected, PlaybackSpeed.Snap(asked));

    [Fact]
    public void Slower_and_faster_step_by_5_percent_and_stop_at_the_ends()
    {
        Assert.Equal(0.95, PlaybackSpeed.Slower(1.0));
        Assert.Equal(1.05, PlaybackSpeed.Faster(1.0));
        Assert.Equal(0.5, PlaybackSpeed.Slower(0.5));
        Assert.Equal(1.25, PlaybackSpeed.Faster(1.25));
        double s = 1.0;
        for (int i = 0; i < 10; i++) s = PlaybackSpeed.Slower(s);
        Assert.Equal(0.5, s); // no drift after many steps
        Assert.True(PlaybackSpeed.IsAllowed(0.65));
        Assert.False(PlaybackSpeed.IsAllowed(0.66));
        Assert.False(PlaybackSpeed.IsAllowed(1.3));
    }

    [Fact]
    public void The_heard_sample_subtracts_what_the_stretcher_holds_and_the_latency_in_source_frames()
    {
        // 20 ms of device latency at half speed covers 441 source frames; the stretcher holds 4000 more.
        var clock = new PlaybackClock(FramesPlayed: 50_000, Generation: 1, Underruns: 0, OutputLatencySeconds: 0.020, HeldFrames: 4000, Speed: 0.5);
        Assert.Equal(1000 + 50_000 - 4000 - 441, PlaybackSpeed.Heard(1000, clock, Sr));
        // At speed 1 with nothing held it is the old rule: anchor + played - latency.
        Assert.Equal(1000 + 50_000 - 882, PlaybackSpeed.Heard(1000, clock with { HeldFrames = 0, Speed = 1 }, Sr));
        // default(PlaybackClock) has speed 0; it counts as 1.
        Assert.Equal(5, PlaybackSpeed.Heard(5, default, Sr));
    }

    [Fact]
    public async Task At_half_speed_the_playhead_moves_half_as_fast_and_stays_on_the_track_timeline()
    {
        using var rig = new PlayerRig(chunkSamples: 1000);
        await rig.LoadAsync(seed: 4, length: 3500);
        rig.Jobs.WaitIdle();

        rig.Player.SetSpeed(0.5);
        Assert.Equal(0.5, rig.Now.Speed);
        rig.Player.Play();
        Assert.Equal(0.5, rig.Audio.Speed);

        rig.Tick(1000);
        Assert.Equal(500, rig.Now.PositionSamples);
        rig.Player.Seek(2000.0 / Sr);
        rig.Tick(400);
        Assert.Equal(2200, rig.Now.PositionSamples);
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);

        // Back to normal while playing: the playhead carries on from where it is.
        rig.Player.SetSpeed(1);
        rig.Tick(300);
        Assert.Equal(2500, rig.Now.PositionSamples);

        rig.Tick(1000);
        Assert.Equal(PlayerStatus.Ended, rig.Now.Status);
        Assert.Equal(0, rig.Player.Underruns);
    }

    [Fact]
    public async Task The_end_waits_for_the_stretcher_to_play_out_what_it_holds()
    {
        using var rig = new PlayerRig(chunkSamples: 1000);
        await rig.LoadAsync(seed: 5, length: 2000);
        rig.Jobs.WaitIdle();
        rig.Player.SetSpeed(0.5);
        rig.Audio.SimulatedHeldFrames = 300;
        rig.Player.Play();

        rig.Tick(4000); // every frame taken from the queue, but the stretcher still holds 300
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);
        Assert.Equal(1700, rig.Now.PositionSamples);

        rig.Audio.SimulatedHeldFrames = 0; // played out
        rig.Tick(1);
        Assert.Equal(PlayerStatus.Ended, rig.Now.Status);
        Assert.Equal(2000, rig.Now.PositionSamples);
    }

    [Fact]
    public async Task Speeds_off_the_steps_or_out_of_range_are_refused_with_a_sentence()
    {
        using var rig = new PlayerRig();
        await rig.LoadAsync(seed: 1, length: 5000);
        var off = Assert.Throws<PlayerRefusedException>(() => rig.Player.SetSpeed(0.33));
        Assert.Contains("50", off.Message);
        Assert.Throws<PlayerRefusedException>(() => rig.Player.SetSpeed(1.5));
        Assert.Equal(1.0, rig.Now.Speed);
    }

    [Fact]
    public async Task Without_a_time_stretcher_only_normal_speed_is_allowed()
    {
        using var rig = new PlayerRig();
        await rig.LoadAsync(seed: 1, length: 5000);
        rig.Audio.TimeStretch = Capability.No("No stretcher here.");
        var ex = Assert.Throws<PlayerRefusedException>(() => rig.Player.SetSpeed(0.75));
        Assert.Equal("No stretcher here.", ex.Message);
        rig.Player.SetSpeed(1);
        Assert.Equal(1.0, rig.Now.Speed);
    }

    [Fact]
    public void Live_mode_refuses_a_speed_change()
    {
        using var rig = new PlayerRig();
        rig.Player.SetLive(new PlayerLive("Some app", 8, false));
        var ex = Assert.Throws<PlayerRefusedException>(() => rig.Player.SetSpeed(0.75));
        Assert.Contains("normal speed", ex.Message);
    }

    [Fact]
    public async Task The_speed_stays_for_the_next_track()
    {
        using var rig = new PlayerRig();
        await rig.LoadAsync(seed: 1, length: 5000);
        rig.Player.SetSpeed(0.8);
        await rig.LoadAsync(seed: 2, length: 5000);
        Assert.Equal(0.8, rig.Now.Speed);
    }
}

/// <summary>Speed together with the A/B loop and the count-in.</summary>
public class PlayerSpeedLoopCountInTests
{
    private const int Sr = PlayerRig.SampleRate;
    private const long Beat300 = 8820; // a beat of a 300 bpm song, in stream frames (output frames at speed 1)

    private static double S(long sample) => (double)sample / Sr;

    [Fact]
    public async Task A_loop_wrap_at_75_percent_keeps_the_heard_position_right()
    {
        using var rig = new PlayerRig();
        await rig.LoadAsync(70, 4000);
        rig.Jobs.WaitIdle();
        rig.Player.SetLoop(S(1500), S(2500));
        rig.Player.SetSpeed(0.75);
        rig.Audio.SimulatedHeldFrames = 300; // the stretcher holds 300 source frames taken but not yet heard
        rig.Player.Play();

        rig.Tick(4000); // 3000 source frames taken, 2700 heard: past the end once, 200 into the second pass
        Assert.Equal(1700, rig.Now.PositionSamples);
        rig.Tick(1000); // 750 more taken: 3450 heard
        Assert.Equal(2450, rig.Now.PositionSamples);
        rig.Tick(4000); // 3000 more: 6450 heard, four passes after the run-up
        Assert.Equal(1500 + (6450 - 2500) % 1000, rig.Now.PositionSamples);
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);

        rig.Player.Pause();
        Assert.Equal(1500 + (6450 - 2500) % 1000, rig.Now.PositionSamples);
        Assert.Equal(0, rig.Player.Underruns);
    }

    /// <summary>The output frame of the first sample louder than a quiet threshold in [from, to), or -1.</summary>
    private static long Onset(float[] tap, long from, long to)
    {
        for (long f = from; f < to && f * 2 < tap.Length; f++) if (Math.Abs(tap[f * 2]) > 0.05f) return f;
        return -1;
    }

    /// <summary>Each tick starts at its output frame and is as short as at speed 1 (it has died away 45 ms after it starts).</summary>
    private static void AssertTicks(float[] tap, IReadOnlyList<long> onsets)
    {
        for (int k = 0; k < onsets.Count; k++)
        {
            long at = onsets[k];
            long onset = Onset(tap, at > 0 ? at - Beat300 / 4 : 0, at + Beat300 / 4);
            Assert.InRange(onset, at - 2, at + 16);
            long until = k + 1 < onsets.Count ? onsets[k + 1] : at + Beat300 / 2;
            for (long f = at + (long)(0.045 * Sr); f < until - 2; f++)
                Assert.True(Math.Abs(tap[f * 2]) < 1e-3f, $"beat {k + 1}: still sounding at output frame {f}");
        }
    }

    [Theory]
    [InlineData(0.75)]
    [InlineData(0.5)]
    [InlineData(1.25)]
    public async Task Count_in_clicks_follow_the_song_at_any_speed_and_the_music_follows_the_last(double speed)
    {
        // The clicks are the song's beats: at 75 % a 300 bpm song is heard at 225 bpm, and so are its clicks.
        using var rig = new PlayerRig();
        var (track, _) = await rig.LoadAsync(71, 40_000);
        rig.Jobs.WaitIdle();
        rig.Player.SetCountIn(true, 2, 300, null);
        rig.Player.SetSpeed(speed);
        rig.Player.Play();
        Assert.Equal(track.Sources.Count, rig.Audio.OpenConfig!.UnstretchedStem); // the click channel is left out of the stretch

        long beat = (long)Math.Round(Beat300 / speed); // a beat of the song, in output frames at this speed
        rig.Tick(beat - 4);
        Assert.Equal(1, rig.Now.CountIn!.Beat);
        rig.Tick(8);
        Assert.Equal(2, rig.Now.CountIn!.Beat);
        rig.Tick(beat - 8);
        Assert.Equal(2, rig.Now.CountIn!.Beat);
        Assert.Equal(0, rig.Now.PositionSamples);
        rig.Tick(8); // two beats of the song: the music has started
        Assert.Equal(0, rig.Now.CountIn!.Beat);
        rig.Tick(1000);
        Assert.InRange(rig.Now.PositionSamples, (long)(1000 * speed) - 16, (long)(1000 * speed) + 16);

        AssertTicks(rig.ReadTap(), [0, beat]);
    }

    [Fact]
    public async Task Changing_the_speed_during_the_count_in_keeps_the_clicks_on_the_songs_beat()
    {
        using var rig = new PlayerRig();
        await rig.LoadAsync(72, 40_000);
        rig.Jobs.WaitIdle();
        rig.Player.SetCountIn(true, 3, 300, null);
        rig.Player.Play();
        rig.Tick(Beat300 / 2);
        rig.Player.SetSpeed(0.75); // the clicks still queued are written again for 0.75, from the same point of the count
        long second = Beat300 / 2 + (long)Math.Round(Beat300 / 2 / 0.75); // the rest of the first beat, at 75 %
        rig.Tick(second - Beat300 / 2 - 4);
        Assert.Equal(1, rig.Now.CountIn!.Beat);
        rig.Tick(8);
        Assert.Equal(2, rig.Now.CountIn!.Beat);
        long third = second + (long)Math.Round(Beat300 / 0.75);
        long music = third + (long)Math.Round(Beat300 / 0.75);
        rig.Tick(music - second - 4 + 10);
        Assert.Equal(0, rig.Now.CountIn!.Beat);
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);

        AssertTicks(rig.ReadTap(), [0, second, third]);
    }
}
