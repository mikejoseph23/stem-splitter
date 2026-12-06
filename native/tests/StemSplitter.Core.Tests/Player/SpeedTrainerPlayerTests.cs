#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Player;

namespace StemSplitter.Core.Tests;

/// <summary>
/// The trainer in the player, on the fake engine: the rules that need the feeder's thread (passes counted at the heard
/// wrap, a step through the speed path, the stop conditions). The full matrix through the command bus is B7's.
/// </summary>
public class SpeedTrainerPlayerTests
{
    private const int Sr = PlayerRig.SampleRate;

    private static double S(long sample) => (double)sample / Sr;

    /// <summary>A track with a loop from 1000 to 2000 that is on, paused at 0.</summary>
    private static async Task<PlayerRig> LoopedAsync()
    {
        var rig = new PlayerRig();
        await rig.LoadAsync(41, 4000);
        rig.Jobs.WaitIdle();
        rig.Player.SetLoop(S(1000), S(2000), LoopSnap.Off);
        return rig;
    }

    /// <summary>Plays in small steps until <paramref name="wraps"/> more wraps are heard; the speed after each one.</summary>
    private static List<double> PlayWraps(PlayerRig rig, int wraps)
    {
        var speeds = new List<double>();
        long last = rig.Now.PositionSamples;
        for (int guard = 0; speeds.Count < wraps && guard < 100_000; guard++)
        {
            rig.Tick(7);
            long pos = rig.Now.PositionSamples;
            if (pos < last) speeds.Add(rig.Now.Speed);
            last = pos;
        }
        Assert.Equal(wraps, speeds.Count);
        return speeds;
    }

    [Fact]
    public async Task From_the_loops_start_the_speed_steps_after_every_two_heard_passes_and_stays_at_the_target()
    {
        using var rig = await LoopedAsync();
        rig.Player.SetTrainer(new TrainerChange());
        Assert.Equal(0.7, rig.Now.Speed); // the start speed at once
        Assert.Equal(new PlayerTrainer(true, 70, 5, 2, 100, 1, 12, false), rig.Now.Trainer);

        rig.Player.Play(); // from 0: the run plays into the loop, which starts pass 1
        var speeds = PlayWraps(rig, 14);
        // Wrap k starts pass k + 1: 75 % from pass 3, 100 % from pass 13.
        Assert.Equal(new[] { 0.7, 0.75, 0.75, 0.8, 0.8, 0.85, 0.85, 0.9, 0.9, 0.95, 0.95, 1.0, 1.0, 1.0 }, speeds);
        var t = rig.Now.Trainer!;
        Assert.True(t.On);
        Assert.True(t.Done);
        Assert.Equal(0, t.PassesLeft);
        Assert.Equal(3, t.Pass); // passes 13, 14 and 15 at the target
        Assert.Equal(new[] { 70, 75, 80, 85, 90, 95, 100 }, rig.Seen.Select(s => PlaybackSpeed.ToPercent(s.Speed)).SkipWhile(p => p != 70).Distinct().ToArray());
    }

    [Fact]
    public async Task Started_inside_the_loop_it_counts_from_the_next_wrap_and_pausing_keeps_the_count()
    {
        using var rig = await LoopedAsync();
        rig.Player.Seek(S(1500));
        rig.Player.Play();
        rig.Player.SetTrainer(new TrainerChange { Start = 80, Step = 10, Every = 1, Target = 100 });
        Assert.Equal(new[] { 0.8, 0.9 }, PlayWraps(rig, 2)); // the half pass it started in is not counted
        rig.Tick(70);
        rig.Player.Pause();
        Assert.Equal(0.9, rig.Now.Speed); // still pass 2
        Assert.Equal(1, rig.Now.Trainer!.PassesLeft);
        rig.Player.Play();
        Assert.Equal(new[] { 1.0 }, PlayWraps(rig, 1));
        Assert.True(rig.Now.Trainer!.Done);
    }

    [Fact]
    public async Task Moving_a_loop_edge_while_it_plays_keeps_the_trainer_and_its_count()
    {
        using var rig = await LoopedAsync();
        rig.Player.SetTrainer(new TrainerChange { Start = 70, Step = 5, Every = 2, Target = 80 });
        rig.Player.Play();
        Assert.Equal(new[] { 0.7 }, PlayWraps(rig, 1)); // pass 2 begins
        rig.Tick(140);
        rig.Player.SetLoop(null, S(1800), LoopSnap.Off); // the end moves in, ahead of the playhead
        Assert.True(rig.Now.Trainer!.On);
        Assert.Equal(new[] { 0.75, 0.75, 0.8 }, PlayWraps(rig, 3)); // pass 3 at 75 %, then 80 % from pass 5
        Assert.Equal(1800, rig.Now.Loop is { } l ? (long)Math.Round(l.End * Sr) : 0);
        Assert.True(rig.Now.Trainer!.Done);
    }

    [Fact]
    public async Task A_speed_set_by_hand_or_the_loop_turned_off_stops_it_and_leaves_the_speed()
    {
        using var rig = await LoopedAsync();
        rig.Player.SetTrainer(new TrainerChange { Start = 60, Every = 1 });
        rig.Player.Play();
        Assert.Equal(new[] { 0.65 }, PlayWraps(rig, 1));
        rig.Player.SetSpeed(0.65); // the same speed, set by hand, still takes over
        Assert.False(rig.Now.Trainer!.On);
        PlayWraps(rig, 2);
        Assert.Equal(0.65, rig.Now.Speed);

        rig.Player.SetTrainer(new TrainerChange { On = true });
        Assert.Equal(0.6, rig.Now.Speed);
        rig.Player.SetLoopOn(false);
        Assert.False(rig.Now.Trainer!.On);
        Assert.Equal(0.6, rig.Now.Speed);
        Assert.Throws<PlayerRefusedException>(() => rig.Player.SetTrainer(new TrainerChange()));
    }

    [Fact]
    public async Task It_refuses_without_a_loop_or_a_time_stretcher_and_a_load_forgets_it()
    {
        using var rig = new PlayerRig();
        Assert.Throws<PlayerRefusedException>(() => rig.Player.SetTrainer(new TrainerChange())); // no track
        await rig.LoadAsync(42, 4000);
        rig.Jobs.WaitIdle();
        var noLoop = Assert.Throws<PlayerRefusedException>(() => rig.Player.SetTrainer(new TrainerChange()));
        Assert.Equal(Core.Localization.CoreText.Get("Player.TrainerNeedsLoop"), noLoop.Message);

        rig.Player.SetLoop(S(1000), S(2000), LoopSnap.Off);
        rig.Audio.TimeStretch = Platform.Capability.No("No stretcher here.");
        Assert.Equal("No stretcher here.", Assert.Throws<PlayerRefusedException>(() => rig.Player.SetTrainer(new TrainerChange())).Message);
        rig.Audio.TimeStretch = Platform.Capability.Yes;

        // Off: only the values are saved.
        rig.Player.SetTrainer(new TrainerChange { Start = 85, Step = 15, Every = 3, Target = 55, On = false });
        Assert.Equal(new SpeedTrainerPlan(85, 15, 3, 55), rig.Settings.TrainerPlan);
        Assert.Null(rig.Now.Trainer);
        Assert.Equal(1.0, rig.Now.Speed);

        rig.Player.SetTrainer(new TrainerChange { Every = 1 }); // the rest from the settings
        Assert.Equal(new PlayerTrainer(true, 85, 15, 1, 55, 1, 2, false), rig.Now.Trainer);
        rig.Player.StopTrainer();
        Assert.False(rig.Now.Trainer!.On);
        Assert.Equal(0.85, rig.Now.Speed);

        await rig.LoadAsync(43, 4000);
        Assert.Null(rig.Now.Trainer);
    }
}
