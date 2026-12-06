#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Localization;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;

namespace StemSplitter.Core.Tests;

/// <summary>
/// The speed trainer end to end: <c>trainer.set</c> and <c>trainer.stop</c> as JSON through the command bus to the player
/// on the fake engine and its manual clock, with passes heard as the clock moves. <see cref="SpeedTrainerPlayerTests"/>
/// has the rules on the player alone.
/// </summary>
public class TrainerCommandBusTests
{
    private const int Sr = PlayerRig.SampleRate;
    private const long LoopStart = 1000, LoopEnd = 2000;

    private static double S(long sample) => (double)sample / Sr;

    /// <summary>A track with the loop 1000 to 2000 set and on through the bus, paused at 0.</summary>
    private static async Task<(PlayerRig Rig, PlayerBus Bus)> LoopedAsync(int seed = 220)
    {
        var rig = new PlayerRig();
        await rig.LoadAsync(seed, 4000);
        rig.Jobs.WaitIdle();
        var bus = new PlayerBus(rig);
        await bus.Loop("loop.set", new { start = S(LoopStart), end = S(LoopEnd), snap = "off" });
        return (rig, bus);
    }

    /// <summary>
    /// Plays in small steps until <paramref name="passes"/> more passes have begun (the position wraps); for each, the
    /// pass the trainer reports and the speed in percent once it has begun.
    /// </summary>
    private static List<(int Pass, int Percent)> PlayPasses(PlayerRig rig, int passes)
    {
        var seen = new List<(int, int)>();
        long last = rig.Now.PositionSamples;
        for (int guard = 0; seen.Count < passes && guard < 200_000; guard++)
        {
            rig.Tick(7);
            long pos = rig.Now.PositionSamples;
            if (pos < last) seen.Add((rig.Now.Trainer!.Pass, PlaybackSpeed.ToPercent(rig.Now.Speed)));
            last = pos;
        }
        Assert.Equal(passes, seen.Count);
        return seen;
    }

    [Fact]
    public async Task The_trainer_steps_from_70_to_100_after_exactly_every_heard_passes_each_and_stays_done()
    {
        var (rig, bus) = await LoopedAsync();
        using var _rig = rig;
        var started = (await bus.Ok<TrainerResult>("trainer.set", new { start = 70, step = 5, every = 2 })).Trainer;
        Assert.Equal(new PlayerTrainer(true, 70, 5, 2, 100, 1, 12, false), started); // 7 speeds of 2 passes: 12 more passes to the last speed
        Assert.Equal(70, (await bus.Ok<PlaybackSpeedResult>("playback.speed")).Percent); // the start speed at once

        await bus.Run("play"); // from 0: a run-up into the loop, which begins pass 1
        // The wrap after pass k begins pass k + 1: two passes at each speed.
        var seen = PlayPasses(rig, 16);
        var expected = Enumerable.Range(2, 16).Select(pass => (pass, Percent: Math.Min(100, 70 + 5 * ((pass - 1) / 2))));
        Assert.Equal(expected.Select(e => e.Percent), seen.Select(s => s.Percent));
        for (int i = 0; i < seen.Count; i++)
        {
            int pass = i + 2; // overall pass number
            var plan = new SpeedTrainerPlan(70, 5, 2, 100);
            Assert.Equal(SpeedTrainer.PassInStep(plan, pass), seen[i].Pass);
        }
        // Done at the target, and it stays there for as long as the loop repeats.
        var done = rig.Now.Trainer!;
        Assert.True(done.On);
        Assert.True(done.Done);
        Assert.Equal(0, done.PassesLeft);
        Assert.Equal(100, PlaybackSpeed.ToPercent(rig.Now.Speed));
        PlayPasses(rig, 3);
        Assert.Equal(100, PlaybackSpeed.ToPercent(rig.Now.Speed));
        Assert.True(rig.Now.Trainer!.Done);

        // Every speed from 70 to 100 was announced once, in order, and none was skipped.
        Assert.Equal(new[] { 70, 75, 80, 85, 90, 95, 100 },
            rig.Seen.Select(s => PlaybackSpeed.ToPercent(s.Speed)).SkipWhile(p => p != 70).Distinct().ToArray());

        var stopped = (await bus.Ok<TrainerResult>("trainer.stop")).Trainer!;
        Assert.False(stopped.On);
        Assert.True(stopped.Done);
        Assert.Equal(100, PlaybackSpeed.ToPercent(rig.Now.Speed));
    }

    [Fact]
    public async Task Every_pass_count_from_1_to_8_steps_on_its_own_pass()
    {
        foreach (int every in new[] { 1, 3, 8 })
        {
            var (rig, bus) = await LoopedAsync(230 + every);
            using var _rig = rig;
            await bus.Ok<TrainerResult>("trainer.set", new { start = 90, step = 5, every, target = 95 });
            await bus.Run("play");
            var seen = PlayPasses(rig, every + 2); // begins passes 2 to every + 3: 90 % for `every` passes, then 95 %
            Assert.Equal(Enumerable.Range(2, every + 2).Select(p => p <= every ? 90 : 95), seen.Select(s => s.Percent));
        }
    }

    [Fact]
    public async Task The_trainer_stops_on_loop_off_loop_clear_a_manual_speed_a_load_and_a_live_session_and_leaves_the_speed()
    {
        // Loop turned off.
        var (rig, bus) = await LoopedAsync(240);
        using var _rig = rig;
        await bus.Run("trainer.set", new { start = 60, every = 1 });
        await bus.Run("play");
        PlayPasses(rig, 1);
        Assert.Equal(65, PlaybackSpeed.ToPercent(rig.Now.Speed));
        await bus.Run("loop.toggle", new { on = false });
        Assert.False(rig.Now.Trainer!.On);
        rig.Tick(3000);
        Assert.Equal(65, PlaybackSpeed.ToPercent(rig.Now.Speed)); // left where it was

        // Loop cleared (it needs a loop turned on again first).
        await bus.Run("loop.toggle", new { on = true });
        await bus.Run("trainer.set", new { start = 60, every = 1 });
        Assert.Equal(60, PlaybackSpeed.ToPercent(rig.Now.Speed));
        await bus.Run("loop.clear");
        Assert.False(rig.Now.Trainer!.On);
        Assert.Equal(60, PlaybackSpeed.ToPercent(rig.Now.Speed));

        // A manual speed, even the speed it is at already.
        await bus.Run("loop.set", new { start = S(LoopStart), end = S(LoopEnd), snap = "off" });
        await bus.Run("trainer.set", new { start = 60, every = 1 });
        Assert.True(rig.Now.Trainer!.On);
        await bus.Run("playback.speed", new { percent = 60 });
        Assert.False(rig.Now.Trainer!.On);
        await bus.Run("playback.speed", new { percent = 90 });
        rig.Tick(3000);
        Assert.Equal(90, PlaybackSpeed.ToPercent(rig.Now.Speed));

        // A load forgets it: no trainer block for the new track, and the speed stays as the player's setting has it.
        await bus.Run("loop.set", new { start = S(LoopStart), end = S(LoopEnd), snap = "off" });
        await bus.Run("trainer.set", new { start = 75 });
        Assert.NotNull(rig.Now.Trainer);
        await rig.LoadAsync(241, 4000);
        rig.Jobs.WaitIdle();
        Assert.Null(rig.Now.Trainer);
        Assert.Null(rig.Now.Loop);

        // A live session ends it and takes the block away; its commands then refuse.
        await bus.Run("loop.set", new { start = S(LoopStart), end = S(LoopEnd), snap = "off" });
        await bus.Run("trainer.set", new { start = 75 });
        Assert.True(rig.Now.Trainer!.On);
        rig.Player.SetLive(new PlayerLive("System", 8, false));
        Assert.Null(rig.Now.Trainer);
        Assert.Equal(StemPlayer.TrainerNotLive, await bus.Fail("trainer.stop"));
    }

    [Fact]
    public async Task The_count_survives_a_pause_and_a_moved_loop_edge()
    {
        var (rig, bus) = await LoopedAsync(250);
        using var _rig = rig;
        await bus.Run("trainer.set", new { start = 70, step = 5, every = 2, target = 80 });
        await bus.Run("play");
        PlayPasses(rig, 1); // pass 2 begins, still 70 %
        Assert.Equal(70, PlaybackSpeed.ToPercent(rig.Now.Speed));

        // Pause and resume in the middle of the pass: nothing is counted or lost.
        rig.Tick(100);
        await bus.Run("pause");
        rig.Idle(5000);
        Assert.True(rig.Now.Trainer!.On);
        await bus.Run("play");
        var seen = PlayPasses(rig, 1); // pass 3: the first of 75 %
        Assert.Equal(75, seen[0].Percent);

        // The end moves in while it plays: the trainer runs on and the pass count carries on.
        rig.Tick(100);
        await bus.Run("loop.set", new { end = S(1800), snap = "off" });
        Assert.True(rig.Now.Trainer!.On);
        Assert.Equal(75, PlaybackSpeed.ToPercent(rig.Now.Speed));
        seen = PlayPasses(rig, 2); // pass 4 (75 %), pass 5 (80 %, the target)
        Assert.Equal(new[] { 75, 80 }, seen.Select(s => s.Percent));
        Assert.True(rig.Now.Trainer!.Done);
    }

    [Fact]
    public async Task The_trainer_refuses_with_a_sentence_with_no_track_no_loop_no_stretcher_in_live_mode_or_for_a_bad_plan()
    {
        using var rig = new PlayerRig();
        var bus = new PlayerBus(rig);
        Assert.Equal(CoreText.Get("Player.OpenTrackFirst"), await bus.Fail("trainer.set"));

        await rig.LoadAsync(260, 4000);
        rig.Jobs.WaitIdle();
        Assert.Equal(CoreText.Get("Player.TrainerNeedsLoop"), await bus.Fail("trainer.set"));

        await bus.Loop("loop.set", new { start = S(LoopStart), end = S(LoopEnd), snap = "off" });
        await bus.Run("loop.toggle", new { on = false });
        Assert.Equal(CoreText.Get("Player.TrainerNeedsLoop"), await bus.Fail("trainer.set")); // a loop that is set but off
        await bus.Run("loop.toggle", new { on = true });

        // The engine cannot stretch: the capability says why.
        rig.Audio.TimeStretch = Capability.No("Time stretch is not built into this engine.");
        Assert.Equal("Time stretch is not built into this engine.", await bus.Fail("trainer.set"));
        Assert.Null(rig.Now.Trainer);
        Assert.Equal(1.0, rig.Now.Speed);
        rig.Audio.TimeStretch = Capability.Yes;

        // Values off the rules, each with its own sentence; nothing starts.
        Assert.StartsWith("The trainer's start and target speeds must be", await bus.Fail("trainer.set", new { start = 72 }));
        Assert.StartsWith("The trainer's start and target speeds must be", await bus.Fail("trainer.set", new { target = 130 }));
        Assert.StartsWith("The trainer's step must be", await bus.Fail("trainer.set", new { step = 20 }));
        Assert.StartsWith("The trainer plays each speed", await bus.Fail("trainer.set", new { every = 9 }));
        Assert.StartsWith("The start and target speeds are the same", await bus.Fail("trainer.set", new { start = 100, target = 100 }));
        Assert.Null(rig.Now.Trainer);
        Assert.Equal(1.0, rig.Now.Speed);

        // Off: only saves, even where it could not start.
        var saved = await bus.Ok<TrainerResult>("trainer.set", new { start = 80, step = 10, every = 3, target = 110, on = false });
        Assert.Null(saved.Trainer);
        Assert.Equal(new SpeedTrainerPlan(80, 10, 3, 110), rig.Settings.TrainerPlan);

        // Live mode: both commands refuse with the live sentence.
        rig.Player.SetLive(new PlayerLive("System", 8, false));
        Assert.Equal(StemPlayer.TrainerNotLive, await bus.Fail("trainer.set"));
        Assert.Equal(StemPlayer.TrainerNotLive, await bus.Fail("trainer.stop"));
    }

    [Fact]
    public async Task A_count_in_play_at_the_start_of_a_trained_loop_counts_in_once_at_the_current_speed_and_the_passes_start_after_it()
    {
        var (rig, bus) = await LoopedAsync(270);
        using var _rig = rig;
        await bus.Run("countin.set", new { on = true, beats = 2, bpm = 300, fromLoopStart = true });
        await bus.Run("seek", new { seconds = S(1500) }); // inside the loop: play starts from the loop's start, after the clicks
        await bus.Run("trainer.set", new { start = 70, step = 5, every = 1, target = 80 });
        Assert.Equal(70, PlaybackSpeed.ToPercent(rig.Now.Speed));

        await bus.Run("play");
        // The clicks: beat 1, beat 2, then the music. The trainer counts nothing meanwhile and the speed is the start speed.
        var beats = new List<int> { rig.Now.CountIn!.Beat };
        for (int guard = 0; beats[^1] != 0 && guard < 100_000; guard++)
        {
            rig.Tick(7);
            int now = rig.Now.CountIn!.Beat;
            if (now != beats[^1]) beats.Add(now);
            if (now != 0)
            {
                Assert.Equal(70, PlaybackSpeed.ToPercent(rig.Now.Speed));
                Assert.Equal(1, rig.Now.Trainer!.Pass);
                Assert.Equal(2, rig.Now.Trainer.PassesLeft);
                Assert.Equal(LoopStart, rig.Now.PositionSamples); // waiting at the loop's start, not at 1500
            }
        }
        Assert.Equal(new[] { 1, 2, 0 }, beats);
        Assert.Equal(70, PlaybackSpeed.ToPercent(rig.Now.Speed));
        Assert.Equal(1, rig.Now.Trainer!.Pass);

        // Pass 1 plays from the loop's start (1000 to 2000) at 70 %, then each wrap steps up, and no wrap counts in again.
        long start = rig.Now.PositionSamples;
        Assert.InRange(start, LoopStart, LoopStart + 100);
        var seen = new List<int>();
        long last = start;
        for (int guard = 0; seen.Count < 3 && guard < 100_000; guard++)
        {
            rig.Tick(7);
            Assert.Equal(0, rig.Now.CountIn!.Beat);
            if (rig.Now.PositionSamples < last) seen.Add(PlaybackSpeed.ToPercent(rig.Now.Speed));
            last = rig.Now.PositionSamples;
        }
        Assert.Equal(new[] { 75, 80, 80 }, seen); // one pass at each of 70 and 75, then 80 %
        Assert.True(rig.Now.Trainer!.Done);
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);
    }
}
