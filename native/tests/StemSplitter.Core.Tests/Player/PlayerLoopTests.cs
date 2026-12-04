#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Player;

namespace StemSplitter.Core.Tests;

public class LoopMathTests
{
    [Theory]
    [InlineData(0, 0, 0)]        // nothing played yet
    [InlineData(0, 1499, 1499)]  // the run-up before the loop
    [InlineData(0, 2499, 2499)]  // the last frame before the end
    [InlineData(0, 2500, 1500)]  // the first wrap
    [InlineData(0, 3499, 2499)]
    [InlineData(0, 3500, 1500)]  // the second wrap
    [InlineData(2000, 500, 1500)] // a run that began inside the loop
    [InlineData(2500, 0, 2500)]  // a run that began at the end: the first frame it plays is the start
    [InlineData(2500, 1, 1501)]
    public void The_source_is_linear_up_to_the_end_then_periodic(long anchor, long consumed, long expected) =>
        Assert.Equal(expected, LoopMath.SourceAt(anchor, consumed, 1500, 2500, engaged: true));

    [Fact]
    public void A_run_that_does_not_engage_is_linear()
    {
        Assert.Equal(3700, LoopMath.SourceAt(3000, 700, 1500, 2500, engaged: false));
        Assert.True(LoopMath.Engages(2500, 2500));
        Assert.False(LoopMath.Engages(2501, 2500));
    }

    [Fact]
    public void Resolve_keeps_the_other_end_when_it_still_makes_a_loop()
    {
        const long n = 10_000, min = 100;
        Assert.Equal((1000L, 3000L), LoopMath.Resolve(3000, 1000, null, n, min));          // swapped
        Assert.Equal((1000L, n), LoopMath.Resolve(1000, null, null, n, min));              // start alone: to the end of the track
        Assert.Equal((0L, 3000L), LoopMath.Resolve(null, 3000, null, n, min));             // end alone: from the top
        Assert.Equal((2000L, 5000L), LoopMath.Resolve(2000, null, (1000, 5000), n, min));  // the end is kept
        Assert.Equal((6000L, n), LoopMath.Resolve(6000, null, (1000, 5000), n, min));      // the end would be before it
        Assert.Equal((1000L, 4000L), LoopMath.Resolve(null, 4000, (1000, 5000), n, min));  // the start is kept
        Assert.Equal((0L, 800L), LoopMath.Resolve(null, 800, (1000, 5000), n, min));       // the start would be after it
        Assert.Equal((9000L, n), LoopMath.Resolve(9000, 20_000, null, n, min));            // clamped to the track
        Assert.Null(LoopMath.Resolve(1000, 1050, null, n, min));                           // too short
        Assert.Null(LoopMath.Resolve(n, null, null, n, min));                              // nothing left after the start
    }

    [Fact]
    public void The_declick_fades_out_before_the_end_and_in_after_a_wrap_and_never_reaches_zero()
    {
        const int fade = 4;
        float[] before = Enumerable.Range(2494, 6).Select(s => LoopMath.WrapGain(s, 1500, 2500, fade, afterWrap: false)).ToArray();
        Assert.Equal(new[] { 1f, 1f, 4 / 5f, 3 / 5f, 2 / 5f, 1 / 5f }, before);
        float[] after = Enumerable.Range(1500, 6).Select(s => LoopMath.WrapGain(s, 1500, 2500, fade, afterWrap: true)).ToArray();
        Assert.Equal(new[] { 1 / 5f, 2 / 5f, 3 / 5f, 4 / 5f, 1f, 1f }, after);
        Assert.Equal(1f, LoopMath.WrapGain(1500, 1500, 2500, fade, afterWrap: false)); // a run that starts at the loop's start does not fade in
        Assert.Equal(2, LoopMath.FadeFrames(0, 8, 220)); // a quarter of a tiny loop at most
    }
}

public class PlayerLoopTests
{
    private const int Sr = PlayerRig.SampleRate;

    private static double S(long sample) => (double)sample / Sr;

    private static float[] Concat(params float[][] parts) => parts.SelectMany(p => p).ToArray();

    [Fact]
    public async Task Playback_wraps_from_the_end_to_the_start_sample_for_sample_and_the_position_follows()
    {
        using var rig = new PlayerRig();
        var (track, seed) = await rig.LoadAsync(40, 4000);
        rig.Jobs.WaitIdle();

        rig.Player.SetLoop(S(1500), S(2500));
        Assert.Equal(new PlayerLoop(S(1500), S(2500), true), rig.Now.Loop);

        rig.Player.Play();
        rig.Tick(2499);
        Assert.Equal(2499, rig.Now.PositionSamples);
        rig.Tick(1);
        Assert.Equal(1500, rig.Now.PositionSamples);  // wrapped
        rig.Tick(1000 + 300);
        Assert.Equal(1800, rig.Now.PositionSamples);  // once round again, and on
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);

        rig.Player.Pause();
        Assert.Equal(1800, rig.Now.PositionSamples);
        PlayerRig.AssertAudio(
            Concat(PlayerRig.Expected(seed, 0, 2500), PlayerRig.Expected(seed, 1500, 1000), PlayerRig.Expected(seed, 1500, 300)),
            rig.ReadTap(), "run-up, two passes and a bit");
        Assert.Equal(0, rig.Player.Underruns);

        rig.Player.Play(); // from where it paused, still looping
        rig.Tick(700);
        Assert.Equal(1500, rig.Now.PositionSamples);
    }

    [Fact]
    public async Task A_loop_ending_at_the_end_of_the_track_never_ends()
    {
        using var rig = new PlayerRig();
        var (_, seed) = await rig.LoadAsync(41, 3000);
        rig.Jobs.WaitIdle();
        rig.Player.SetLoop(S(2000), S(3000));
        rig.Player.Seek(S(2500));
        rig.Player.Play();
        rig.Tick(500);
        Assert.Equal(2000, rig.Now.PositionSamples);
        rig.Tick(5000);
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);
        Assert.Equal(2000, rig.Now.PositionSamples);
        Assert.Equal(0, rig.Player.Underruns);
        _ = seed;
    }

    [Fact]
    public async Task A_seek_past_the_end_plays_on_with_the_loop_kept_and_a_seek_before_it_runs_into_it()
    {
        using var rig = new PlayerRig();
        var (_, seed) = await rig.LoadAsync(42, 4000);
        rig.Jobs.WaitIdle();
        rig.Player.SetLoop(S(1000), S(2000));
        rig.Player.Play();
        rig.Tick(1500);
        Assert.Equal(1500, rig.Now.PositionSamples);

        rig.Player.Seek(S(3000)); // past the end: plays on to the end of the track
        rig.Tick(999);
        Assert.Equal(3999, rig.Now.PositionSamples);
        rig.Tick(1);
        Assert.Equal(PlayerStatus.Ended, rig.Now.Status);
        Assert.NotNull(rig.Now.Loop);
        Assert.True(rig.Now.Loop!.On);
        _ = rig.ReadTap();

        rig.Player.Seek(S(500)); // before the start: a run-up into the loop
        rig.Player.Play();
        rig.Tick(1500);
        Assert.Equal(1000, rig.Now.PositionSamples);
        PlayerRig.AssertAudio(PlayerRig.Expected(seed, 500, 1500), rig.ReadTap(), "the run-up and the loop");
    }

    [Fact]
    public async Task Setting_a_loop_ahead_while_playing_keeps_the_queued_audio()
    {
        using var rig = new PlayerRig();
        var (_, seed) = await rig.LoadAsync(50, 100_000);
        rig.Jobs.WaitIdle();
        rig.Player.Play();
        rig.Tick(200);
        uint generation = rig.Audio.Clock.Generation;

        rig.Player.SetLoop(S(60_000), S(70_000)); // the queue (a second) ends before the new end: it stays
        Assert.Equal(generation, rig.Audio.Clock.Generation);
        Assert.Equal(200, rig.Now.PositionSamples);
        for (int i = 0; i < 6; i++) rig.Tick(10_000);
        rig.Tick(9_800);
        Assert.Equal(60_000, rig.Now.PositionSamples);
        rig.Tick(500);
        Assert.Equal(60_500, rig.Now.PositionSamples);
        PlayerRig.AssertAudio(Concat(PlayerRig.Expected(seed, 0, 70_000), PlayerRig.Expected(seed, 60_000, 500)), rig.ReadTap(), "no gap and no repeat");
        Assert.Equal(0, rig.Player.Underruns);
    }

    [Fact]
    public async Task Setting_a_loop_while_playing_queues_again_when_the_queue_runs_past_the_new_end()
    {
        using var rig = new PlayerRig();
        var (_, seed) = await rig.LoadAsync(43, 4000);
        rig.Jobs.WaitIdle();
        rig.Player.Play();
        rig.Tick(200);

        // The whole track is queued already (the queue holds a second), which runs past the new end: it is queued again.
        rig.Player.SetLoop(S(1000), S(1500));
        rig.Tick(1300);
        Assert.Equal(1000, rig.Now.PositionSamples);
        rig.Tick(100);
        Assert.Equal(1100, rig.Now.PositionSamples);
        PlayerRig.AssertAudio(Concat(PlayerRig.Expected(seed, 0, 1500), PlayerRig.Expected(seed, 1000, 100)), rig.ReadTap(), "a loop set while playing");

        // Moving the end later while inside the loop: what is queued (wraps at 1500) is no longer right; nothing is lost.
        rig.Player.SetLoop(null, S(1800));
        Assert.Equal(new PlayerLoop(S(1000), S(1800), true), rig.Now.Loop);
        rig.Tick(700);
        Assert.Equal(1000, rig.Now.PositionSamples);
        PlayerRig.AssertAudio(PlayerRig.Expected(seed, 1100, 700), rig.ReadTap(), "the end moved later");
    }

    [Fact]
    public async Task Setting_the_end_just_behind_the_playhead_closes_the_loop_there_and_goes_back_to_the_start()
    {
        using var rig = new PlayerRig();
        var (_, seed) = await rig.LoadAsync(44, 4000);
        rig.Jobs.WaitIdle();
        rig.Player.SetLoop(S(500), null);
        Assert.Equal(new PlayerLoop(S(500), S(4000), true), rig.Now.Loop);
        rig.Player.Play();
        rig.Tick(1200);

        rig.Player.SetLoop(null, S(1190)); // the key press for "end here" arrives a moment after the playhead moved on
        Assert.Equal(500, rig.Now.PositionSamples);
        rig.Tick(690);
        Assert.Equal(500, rig.Now.PositionSamples);
        PlayerRig.AssertAudio(Concat(PlayerRig.Expected(seed, 0, 1200), PlayerRig.Expected(seed, 500, 690)), rig.ReadTap(), "closing the loop");
    }

    [Fact]
    public async Task Turning_the_loop_off_with_a_wrap_queued_plays_on_from_the_playhead_and_on_again_loops()
    {
        using var rig = new PlayerRig();
        var (_, seed) = await rig.LoadAsync(45, 4000);
        rig.Jobs.WaitIdle();
        rig.Player.SetLoop(S(1000), S(2000));
        rig.Player.Seek(S(1000));
        rig.Player.Play();
        rig.Tick(1500); // one wrap played, more queued
        Assert.Equal(1500, rig.Now.PositionSamples);

        rig.Player.SetLoopOn(false);
        Assert.False(rig.Now.Loop!.On);
        rig.Tick(1000);
        Assert.Equal(2500, rig.Now.PositionSamples);
        PlayerRig.AssertAudio(Concat(PlayerRig.Expected(seed, 1000, 1000), PlayerRig.Expected(seed, 1000, 1500)), rig.ReadTap(), "off plays on");

        rig.Player.SetLoopOn(true); // past the end: kept, but this run plays on
        rig.Tick(1500);
        Assert.Equal(PlayerStatus.Ended, rig.Now.Status);

        rig.Player.ClearLoop();
        Assert.Null(rig.Now.Loop);
        var refused = Assert.Throws<PlayerRefusedException>(() => rig.Player.SetLoopOn(true));
        Assert.Contains("no loop", refused.Message);
    }

    [Fact]
    public async Task A_loop_over_audio_still_separating_waits_like_playback_and_then_wraps()
    {
        var held = new HeldChunk(2);
        using var rig = new PlayerRig(held: held);
        var (track, seed) = await rig.LoadAsync(46, 4000);
        rig.WaitChunk(track.Id, 1);

        rig.Player.SetLoop(S(500), S(2500)); // the end is in the chunk that is held back
        rig.Player.Play();
        rig.Tick(2000);
        Assert.Equal(PlayerStatus.Buffering, rig.Now.Status);
        Assert.Equal(2000, rig.Now.PositionSamples);

        held.Release();
        rig.Jobs.WaitIdle();
        rig.Player.Pump();
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);
        rig.Tick(600);
        Assert.Equal(600, rig.Now.PositionSamples);
        PlayerRig.AssertAudio(Concat(PlayerRig.Expected(seed, 0, 2500), PlayerRig.Expected(seed, 500, 100)), rig.ReadTap(), "across the stall and the wrap");
    }

    [Fact]
    public async Task The_wrap_fades_out_and_in_without_dropping_a_frame()
    {
        const int fade = 8;
        using var rig = new PlayerRig(loopFade: fade);
        var (_, seed) = await rig.LoadAsync(47, 3000);
        rig.Jobs.WaitIdle();
        rig.Player.SetLoop(S(1000), S(2000));
        rig.Player.Seek(S(1000));
        rig.Player.Play();
        rig.Tick(1100);

        var expected = Concat(PlayerRig.Expected(seed, 1000, 1000), PlayerRig.Expected(seed, 1000, 100));
        for (int i = 0; i < 1100; i++)
        {
            long source = i < 1000 ? 1000 + i : i;
            float g = LoopMath.WrapGain(source, 1000, 2000, fade, afterWrap: i >= 1000);
            expected[i * 2] *= g;
            expected[i * 2 + 1] *= g;
        }
        PlayerRig.AssertAudio(expected, rig.ReadTap(), "the declicked wrap");
    }

    [Fact]
    public async Task Loops_need_a_track_are_refused_in_live_mode_and_are_cleared_by_a_load()
    {
        using var rig = new PlayerRig();
        Assert.Throws<PlayerRefusedException>(() => rig.Player.SetLoop(0, 1));

        await rig.LoadAsync(48, 4000);
        rig.Jobs.WaitIdle();
        Assert.Throws<PlayerRefusedException>(() => rig.Player.SetLoop(null, null));
        Assert.Throws<PlayerRefusedException>(() => rig.Player.SetLoop(S(100), S(105))); // shorter than the minimum
        rig.Player.SetLoop(S(100), S(900));
        Assert.NotNull(rig.Now.Loop);

        await rig.LoadAsync(49, 3000);
        rig.Jobs.WaitIdle();
        Assert.Null(rig.Now.Loop);

        rig.Player.SetLive(new PlayerLive("System", 8, false));
        var refused = Assert.Throws<PlayerRefusedException>(() => rig.Player.SetLoop(S(100), S(900)));
        Assert.Contains("live", refused.Message);
    }
}
