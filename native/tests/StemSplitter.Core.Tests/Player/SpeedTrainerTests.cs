using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;

namespace StemSplitter.Core.Tests;

public class SpeedTrainerTests
{
    private static int[] SpeedsOverPasses(SpeedTrainerPlan plan, int passes) =>
        Enumerable.Range(1, passes).Select(p => SpeedTrainer.SpeedAtPass(plan, p)).ToArray();

    [Fact]
    public void The_default_plan_steps_up_every_two_passes_and_reaches_the_target_on_pass_13()
    {
        var plan = SpeedTrainerPlan.Default;
        Assert.Equal(new SpeedTrainerPlan(70, 5, 2, 100), plan);
        Assert.Equal(new[] { 70, 70, 75, 75, 80, 80, 85, 85, 90, 90, 95, 95, 100, 100, 100 }, SpeedsOverPasses(plan, 15));
        Assert.Equal(12, SpeedTrainer.TotalPasses(plan));
        Assert.False(SpeedTrainer.IsDone(plan, 12));
        Assert.True(SpeedTrainer.IsDone(plan, 13));
        Assert.Equal(new[] { 70, 75, 80, 85, 90, 95, 100 }, SpeedTrainer.Speeds(plan));
    }

    [Fact]
    public void A_start_above_the_target_steps_down()
    {
        var plan = new SpeedTrainerPlan(100, 10, 1, 70);
        Assert.Null(SpeedTrainer.Problem(plan));
        Assert.Equal(new[] { 100, 90, 80, 70, 70 }, SpeedsOverPasses(plan, 5));
        Assert.Equal(3, SpeedTrainer.TotalPasses(plan));
        Assert.True(SpeedTrainer.IsDone(plan, 4));
    }

    [Fact]
    public void A_step_that_does_not_divide_the_range_lands_on_the_target()
    {
        var plan = new SpeedTrainerPlan(70, 10, 1, 95);
        Assert.Equal(new[] { 70, 80, 90, 95, 95 }, SpeedsOverPasses(plan, 5));
        Assert.Equal(new[] { 70, 80, 90, 95 }, SpeedTrainer.Speeds(plan));
        Assert.Equal(3, SpeedTrainer.TotalPasses(plan));
    }

    [Theory]
    [InlineData(1, 1, 12)]
    [InlineData(2, 2, 11)]
    [InlineData(4, 2, 9)]   // the mockup: pass 2 of 2 at 75 %, 9 to go
    [InlineData(12, 2, 1)]
    [InlineData(13, 1, 0)]  // at the target: the passes played there
    [InlineData(15, 3, 0)]
    public void The_snapshot_counts_passes_within_the_step_and_to_the_target(int pass, int inStep, int left)
    {
        var plan = SpeedTrainerPlan.Default;
        Assert.Equal(inStep, SpeedTrainer.PassInStep(plan, pass));
        Assert.Equal(left, SpeedTrainer.PassesLeft(plan, pass));
    }

    [Theory]
    [InlineData(1, 75)]
    [InlineData(2, 75)]
    [InlineData(4, 80)]    // the mockup: pass 2 of 2 at 75 %, next 80 %
    [InlineData(11, 100)]
    [InlineData(12, 100)]
    public void The_next_speed_is_the_step_after_the_one_playing(int pass, int next)
    {
        var plan = SpeedTrainerPlan.Default;
        Assert.Equal(next, SpeedTrainer.NextSpeed(plan, pass));
        Assert.Equal(pass, SpeedTrainer.RunPass(plan, SpeedTrainer.PassInStep(plan, pass), SpeedTrainer.PassesLeft(plan, pass), false));
    }

    [Fact]
    public void At_the_target_there_is_no_next_speed_and_the_run_pass_counts_on()
    {
        var plan = SpeedTrainerPlan.Default;
        Assert.Null(SpeedTrainer.NextSpeed(plan, 13));
        Assert.Equal(13, SpeedTrainer.RunPass(plan, 1, 0, true));
        Assert.Equal(15, SpeedTrainer.RunPass(plan, 3, 0, true));
        Assert.Equal(80, SpeedTrainer.NextSpeed(new SpeedTrainerPlan(100, 10, 1, 70), 2)); // stepping down
    }

    [Fact]
    public void The_time_to_the_target_adds_each_pass_at_its_speed()
    {
        // An 8 s loop: two passes each at 70, 75, … 95 %.
        double expected = new[] { 70, 75, 80, 85, 90, 95 }.Sum(p => 2 * 8 * 100.0 / p);
        Assert.Equal(expected, SpeedTrainer.SecondsToTarget(SpeedTrainerPlan.Default, 8), 6);
        Assert.InRange(expected, 100, 140); // "about 2 minutes"
        Assert.Equal(0, SpeedTrainer.SecondsToTarget(SpeedTrainerPlan.Default, 0));
    }

    [Theory]
    [InlineData(70, 5, 2, 100, null)]
    [InlineData(125, 15, 8, 50, null)]
    [InlineData(72, 5, 2, 100, "Player.TrainerSpeedRange")]   // off the 5 % grid
    [InlineData(45, 5, 2, 100, "Player.TrainerSpeedRange")]   // below the speed range
    [InlineData(70, 5, 2, 130, "Player.TrainerSpeedRange")]   // above it
    [InlineData(70, 7, 2, 100, "Player.TrainerStepRange")]
    [InlineData(70, 20, 2, 100, "Player.TrainerStepRange")]
    [InlineData(70, 0, 2, 100, "Player.TrainerStepRange")]
    [InlineData(70, 5, 0, 100, "Player.TrainerEveryRange")]
    [InlineData(70, 5, 9, 100, "Player.TrainerEveryRange")]
    [InlineData(80, 5, 2, 80, "Player.TrainerSameSpeed")]
    public void Plans_off_the_speed_grid_or_out_of_range_are_refused_with_a_sentence(int start, int step, int every, int target, string? key)
    {
        string? problem = SpeedTrainer.Problem(new SpeedTrainerPlan(start, step, every, target));
        if (key is null)
        {
            Assert.Null(problem);
            return;
        }
        Assert.False(string.IsNullOrWhiteSpace(problem));
        string expected = key switch
        {
            "Player.TrainerSpeedRange" => Core.Localization.CoreText.Format(key, 50, 125, 5),
            "Player.TrainerStepRange" => Core.Localization.CoreText.Format(key, 5, 15, 5),
            "Player.TrainerEveryRange" => Core.Localization.CoreText.Format(key, 1, 8),
            _ => Core.Localization.CoreText.Get(key),
        };
        Assert.Equal(expected, problem);
    }

    [Fact]
    public void A_change_of_speed_is_made_ahead_by_the_device_latency_and_the_stretchers_output_side()
    {
        const int sr = 44100;
        Assert.Equal(0, SpeedTrainer.ChangeLead(new PlaybackClock(0, 1, 0, 0), sr, stretchedAfter: true));
        // 10 ms of device latency at 70 %: 309 source frames.
        var slow = new PlaybackClock(0, 1, 0, 0.010, HeldFrames: 5000, Speed: 0.7);
        Assert.Equal(309 + 2500, SpeedTrainer.ChangeLead(slow, sr, stretchedAfter: true));
        // Leaving the stretcher (to 100 %) takes effect at the heard frame: only the device's latency.
        Assert.Equal(309, SpeedTrainer.ChangeLead(slow, sr, stretchedAfter: false));
        // Entering it (from 100 %): nothing is held yet.
        Assert.Equal(441, SpeedTrainer.ChangeLead(new PlaybackClock(0, 1, 0, 0.010), sr, stretchedAfter: true));
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(0, 2499, 0)]      // the run-up and the first time through
    [InlineData(0, 2500, 1)]      // the first wrap
    [InlineData(0, 3499, 1)]
    [InlineData(0, 3500, 2)]
    [InlineData(2000, 499, 0)]    // a run that began inside the loop
    [InlineData(2000, 500, 1)]
    [InlineData(2500, 1, 1)]      // a run that began at the end wraps on its first frame
    [InlineData(3000, 5000, 0)]   // a run that began after the end never wraps
    public void Wraps_heard_match_the_source_position(long anchor, long consumed, long wraps)
    {
        Assert.Equal(wraps, LoopMath.WrapsHeard(anchor, consumed, 1500, 2500, engaged: true));
        if (wraps > 0) Assert.True(LoopMath.SourceAt(anchor, consumed, 1500, 2500, engaged: true) < 2500);
    }

    [Fact]
    public void A_run_that_does_not_engage_has_no_wraps() =>
        Assert.Equal(0, LoopMath.WrapsHeard(0, 10_000, 1500, 2500, engaged: false));
}
