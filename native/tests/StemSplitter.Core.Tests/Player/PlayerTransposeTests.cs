#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;

namespace StemSplitter.Core.Tests;

/// <summary>The transpose rules, the player's transpose state and its effect on the playhead and the count-in.</summary>
public class PlayerTransposeTests
{
    private const int Sr = PlayerRig.SampleRate;
    private const long Beat300 = 8820; // a beat of output time at 300 bpm

    private static double S(long sample) => (double)sample / Sr;

    [Fact]
    public void Steps_are_one_semitone_and_stop_at_six_either_way()
    {
        Assert.Equal(1, PlaybackTranspose.Up(0));
        Assert.Equal(-1, PlaybackTranspose.Down(0));
        Assert.Equal(6, PlaybackTranspose.Up(6));
        Assert.Equal(-6, PlaybackTranspose.Down(-6));
        Assert.True(PlaybackTranspose.IsAllowed(-6));
        Assert.True(PlaybackTranspose.IsAllowed(6));
        Assert.False(PlaybackTranspose.IsAllowed(7));
        Assert.False(PlaybackTranspose.IsAllowed(-7));
        Assert.Equal("+2", PlaybackTranspose.Format(2));
        Assert.Equal("−1", PlaybackTranspose.Format(-1));
        Assert.Equal("0", PlaybackTranspose.Format(0));
    }

    [Fact]
    public async Task The_transpose_reaches_the_snapshot_and_the_engine_and_back()
    {
        using var rig = new PlayerRig();
        await rig.LoadAsync(seed: 1, length: 5000);
        Assert.Equal(0, rig.Now.Transpose);
        rig.Player.SetTranspose(-1);
        Assert.Equal(-1, rig.Now.Transpose);
        rig.Player.Play();
        Assert.Equal(-1, rig.Audio.Transpose);
        rig.Player.SetTranspose(6);
        Assert.Equal(6, rig.Audio.Transpose);
        rig.Player.SetTranspose(0);
        Assert.Equal(0, rig.Now.Transpose);
        Assert.Equal(0, rig.Audio.Transpose);
    }

    [Fact]
    public async Task A_transpose_out_of_range_is_refused_with_a_sentence_and_changes_nothing()
    {
        using var rig = new PlayerRig();
        await rig.LoadAsync(seed: 1, length: 5000);
        rig.Player.SetTranspose(2);
        var ex = Assert.Throws<PlayerRefusedException>(() => rig.Player.SetTranspose(7));
        Assert.Contains("semitones", ex.Message);
        Assert.Throws<PlayerRefusedException>(() => rig.Player.SetTranspose(-12));
        Assert.Equal(2, rig.Now.Transpose);
    }

    [Fact]
    public async Task Without_a_time_stretcher_only_no_transpose_is_allowed()
    {
        using var rig = new PlayerRig();
        await rig.LoadAsync(seed: 1, length: 5000);
        rig.Audio.TimeStretch = Capability.No("No stretcher here.");
        var ex = Assert.Throws<PlayerRefusedException>(() => rig.Player.SetTranspose(-1));
        Assert.Equal("No stretcher here.", ex.Message);
        rig.Player.SetTranspose(0);
        Assert.Equal(0, rig.Now.Transpose);
    }

    [Fact]
    public void Live_mode_refuses_a_transpose()
    {
        using var rig = new PlayerRig();
        rig.Player.SetLive(new PlayerLive("Some app", 8, false));
        var ex = Assert.Throws<PlayerRefusedException>(() => rig.Player.SetTranspose(-1));
        Assert.Contains("never transposed", ex.Message);
    }

    [Fact]
    public void Live_audio_plays_untransposed_whatever_was_set_before()
    {
        using var rig = new Live.LiveRig(Live.LiveSessionTests.Music(1));
        rig.Player.SetTranspose(3);
        rig.Player.SetSpeed(0.75);
        rig.Start();
        Assert.Equal(0, rig.Player.Current.Transpose);
        Assert.Equal(0, rig.Audio.Transpose);
        Assert.Equal(1.0, rig.Audio.Speed);
        Assert.Throws<PlayerRefusedException>(() => rig.Player.SetTranspose(1));
    }

    [Fact]
    public async Task The_transpose_stays_for_the_next_track_as_the_speed_does()
    {
        using var rig = new PlayerRig();
        await rig.LoadAsync(seed: 1, length: 5000);
        rig.Player.SetSpeed(0.75);
        rig.Player.SetTranspose(-1);
        await rig.LoadAsync(seed: 2, length: 5000);
        Assert.Equal(0.75, rig.Now.Speed);
        Assert.Equal(-1, rig.Now.Transpose);
        rig.Player.Play();
        Assert.Equal(-1, rig.Audio.Transpose); // the engine opened for the new track gets it too
    }

    [Fact]
    public async Task Toggling_a_transpose_while_playing_neither_flushes_nor_moves_the_playhead()
    {
        // The engine keeps its clock continuous through the stretcher engaging and leaving (TransposeRenderTests); the
        // player must not restart the run around it, so nothing queued is dropped and the playhead carries on.
        using var rig = new PlayerRig(chunkSamples: 1000);
        await rig.LoadAsync(seed: 4, length: 6000);
        rig.Jobs.WaitIdle();
        rig.Player.Play();
        rig.Tick(1000);
        uint generation = rig.Audio.Clock.Generation;
        long played = rig.Audio.Clock.FramesPlayed;

        rig.Player.SetTranspose(2);
        Assert.Equal(generation, rig.Audio.Clock.Generation);
        Assert.Equal(played, rig.Audio.Clock.FramesPlayed);
        Assert.Equal(1000, rig.Now.PositionSamples);
        rig.Tick(500);
        Assert.Equal(1500, rig.Now.PositionSamples);
        rig.Player.SetTranspose(0);
        Assert.Equal(generation, rig.Audio.Clock.Generation);
        rig.Tick(500);
        Assert.Equal(2000, rig.Now.PositionSamples);
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);
        Assert.Equal(0, rig.Player.Underruns);
    }

    [Fact]
    public async Task A_loop_wrap_with_a_transpose_on_keeps_the_heard_position_right()
    {
        using var rig = new PlayerRig();
        await rig.LoadAsync(70, 4000);
        rig.Jobs.WaitIdle();
        rig.Player.SetLoop(S(1500), S(2500));
        rig.Player.SetTranspose(-1);
        rig.Audio.SimulatedHeldFrames = 300; // the stretcher runs at speed 1 while transposed and holds 300 frames
        rig.Player.Play();

        rig.Tick(3000); // 3000 taken, 2700 heard: past the end once, 200 into the second pass
        Assert.Equal(1700, rig.Now.PositionSamples);
        rig.Tick(750); // 3450 heard
        Assert.Equal(2450, rig.Now.PositionSamples);
        rig.Tick(3000); // 6450 heard
        Assert.Equal(1500 + (6450 - 2500) % 1000, rig.Now.PositionSamples);
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);
        Assert.Equal(0, rig.Player.Underruns);
    }

    [Fact]
    public async Task The_end_waits_for_the_stretcher_while_transposed_at_speed_1()
    {
        using var rig = new PlayerRig(chunkSamples: 1000);
        await rig.LoadAsync(seed: 5, length: 2000);
        rig.Jobs.WaitIdle();
        rig.Player.SetTranspose(3);
        rig.Audio.SimulatedHeldFrames = 300;
        rig.Player.Play();
        rig.Tick(2500);
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);
        rig.Audio.SimulatedHeldFrames = 0;
        rig.Tick(1);
        Assert.Equal(PlayerStatus.Ended, rig.Now.Status);
    }

    [Fact]
    public async Task A_transpose_during_the_count_in_keeps_the_clicks_as_they_were()
    {
        using var rig = new PlayerRig();
        await rig.LoadAsync(72, 40_000);
        rig.Jobs.WaitIdle();
        rig.Player.SetCountIn(true, 3, 300, null);
        rig.Player.Play();
        rig.Tick(Beat300 / 2);
        rig.Player.SetTranspose(-2); // the speed is unchanged, so the queued clicks stay queued: no recount
        rig.Tick(Beat300 - 4);
        Assert.Equal(2, rig.Now.CountIn!.Beat);
        rig.Tick(Beat300 * 3 / 2 + 10);
        Assert.Equal(0, rig.Now.CountIn!.Beat);
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);

        // The clicks land on every beat of output time and are as short as ever (FakeAudioEngine transposes nothing; the
        // shim keeps the click channel out of the stretcher, SpeedRenderTests checks their pitch).
        var tap = rig.ReadTap();
        for (int k = 0; k < 3; k++)
        {
            long at = k * Beat300;
            long onset = -1;
            for (long f = at > 0 ? at - Beat300 / 2 : 0; f < at + Beat300 / 2; f++) if (Math.Abs(tap[f * 2]) > 0.05f) { onset = f; break; }
            Assert.InRange(onset, at, at + 16);
        }
    }
}
