using StemSplitter.Core.Localization;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Player;

/// <summary>
/// The speed trainer's rules: from <paramref name="Start"/> percent, <paramref name="Step"/> percent closer to
/// <paramref name="Target"/> every <paramref name="Every"/> passes of the loop, then stay at the target. Every speed is
/// on the playback speed's grid (<see cref="PlaybackSpeed.Step"/>); a start above the target steps down.
/// </summary>
/// <param name="Start">The first speed, in percent (70).</param>
/// <param name="Step">How much each step changes the speed, in percent (5).</param>
/// <param name="Every">How many passes are played at each speed before the next step (2).</param>
/// <param name="Target">The last speed, in percent (100).</param>
public sealed record SpeedTrainerPlan(int Start, int Step, int Every, int Target)
{
    /// <summary>The plan the settings start with: from 70 % to 100 %, up 5 % every 2 passes.</summary>
    public static SpeedTrainerPlan Default { get; } = new(SpeedTrainer.DefaultStart, SpeedTrainer.DefaultStep, SpeedTrainer.DefaultEvery, SpeedTrainer.DefaultTarget);
}

/// <summary>
/// The speed trainer in the snapshot; null until the trainer has been started on the open track, and in live mode.
/// </summary>
/// <param name="On">True while it runs. A trainer that stopped keeps its block, with the pass it stopped at.</param>
/// <param name="Start">The first speed, in percent.</param>
/// <param name="Step">The step, in percent.</param>
/// <param name="Every">Passes at each speed.</param>
/// <param name="Target">The last speed, in percent.</param>
/// <param name="Pass">
/// Which pass at the current speed is playing, from 1 (the app shows "pass 2 of 2"); at the target, the passes played
/// there. Moves without a change event, like the position.
/// </param>
/// <param name="PassesLeft">Passes until the target speed, counting the one playing; 0 at the target. Moves without a change event.</param>
/// <param name="Done">True once the target speed is reached; the trainer stays on, at the target.</param>
public sealed record PlayerTrainer(bool On, int Start, int Step, int Every, int Target, int Pass, int PassesLeft, bool Done);

/// <summary>
/// One <see cref="IPlayer.SetTrainer"/> call: the values given replace the saved ones (<c>trainer.start</c> and the
/// rest in the settings); with <see cref="On"/> the trainer starts on the loop, without it the values are only saved.
/// </summary>
public sealed record TrainerChange
{
    /// <summary>The first speed, in percent.</summary>
    public int? Start { get; init; }

    /// <summary>The step, in percent.</summary>
    public int? Step { get; init; }

    /// <summary>Passes at each speed.</summary>
    public int? Every { get; init; }

    /// <summary>The last speed, in percent.</summary>
    public int? Target { get; init; }

    /// <summary>True (the default) starts the trainer; false saves the values and stops a trainer that runs.</summary>
    public bool On { get; init; } = true;
}

/// <summary>
/// The speed trainer's pure rules. Passes are numbered from 1 across the whole run of the trainer: pass <c>n</c> plays at
/// <see cref="SpeedAtPass"/>; the trainer reaches the target on pass <see cref="TotalPasses"/> + 1.
/// </summary>
public static class SpeedTrainer
{
    /// <summary>The first speed the settings start with, in percent.</summary>
    public const int DefaultStart = 70;

    /// <summary>The step the settings start with, in percent.</summary>
    public const int DefaultStep = 5;

    /// <summary>Passes at each speed the settings start with.</summary>
    public const int DefaultEvery = 2;

    /// <summary>The target the settings start with, in percent.</summary>
    public const int DefaultTarget = 100;

    /// <summary>The slowest start or target, in percent (the playback speed's range).</summary>
    public static int MinPercent => PlaybackSpeed.ToPercent(PlaybackSpeed.Min);

    /// <summary>The fastest start or target, in percent.</summary>
    public static int MaxPercent => PlaybackSpeed.ToPercent(PlaybackSpeed.Max);

    /// <summary>The grid every speed and step is on, in percent (5).</summary>
    public static int GridPercent => PlaybackSpeed.ToPercent(PlaybackSpeed.Step);

    /// <summary>The smallest step, in percent.</summary>
    public const int MinStep = 5;

    /// <summary>The largest step, in percent (the app offers 5, 10 and 15).</summary>
    public const int MaxStep = 15;

    /// <summary>The fewest passes at each speed.</summary>
    public const int MinEvery = 1;

    /// <summary>The most passes at each speed.</summary>
    public const int MaxEvery = 8;

    /// <summary>
    /// Why <paramref name="plan"/> cannot run, as a sentence for the user, or null when it can: start and target in the
    /// speed range and on its grid, a step on the grid from <see cref="MinStep"/> to <see cref="MaxStep"/>, passes from
    /// <see cref="MinEvery"/> to <see cref="MaxEvery"/>, and a start that differs from the target.
    /// </summary>
    public static string? Problem(SpeedTrainerPlan plan)
    {
        if (!OnSpeedGrid(plan.Start) || !OnSpeedGrid(plan.Target))
            return CoreText.Format("Player.TrainerSpeedRange", MinPercent, MaxPercent, GridPercent);
        if (plan.Step < MinStep || plan.Step > MaxStep || plan.Step % GridPercent != 0)
            return CoreText.Format("Player.TrainerStepRange", MinStep, MaxStep, GridPercent);
        if (plan.Every < MinEvery || plan.Every > MaxEvery)
            return CoreText.Format("Player.TrainerEveryRange", MinEvery, MaxEvery);
        if (plan.Start == plan.Target) return CoreText.Get("Player.TrainerSameSpeed");
        return null;
    }

    private static bool OnSpeedGrid(int percent) => percent >= MinPercent && percent <= MaxPercent && PlaybackSpeed.IsAllowed(percent / 100.0);

    /// <summary>How many steps the plan takes to reach its target (the last one may be shorter, so it lands on the target).</summary>
    public static int Steps(SpeedTrainerPlan plan) =>
        plan.Step <= 0 ? 0 : (Math.Abs(plan.Target - plan.Start) + plan.Step - 1) / plan.Step;

    /// <summary>Passes played before the target speed: <see cref="Steps"/> times <see cref="SpeedTrainerPlan.Every"/>.</summary>
    public static int TotalPasses(SpeedTrainerPlan plan) => Steps(plan) * Math.Max(1, plan.Every);

    /// <summary>
    /// The speed of pass <paramref name="pass"/> (from 1) in percent: the start, a step closer to the target after every
    /// <see cref="SpeedTrainerPlan.Every"/> passes, never past the target.
    /// </summary>
    public static int SpeedAtPass(SpeedTrainerPlan plan, int pass)
    {
        int steps = Math.Min(Steps(plan), Math.Max(0, pass - 1) / Math.Max(1, plan.Every));
        int moved = Math.Min(Math.Abs(plan.Target - plan.Start), steps * plan.Step);
        return plan.Target >= plan.Start ? plan.Start + moved : plan.Start - moved;
    }

    /// <summary>True when pass <paramref name="pass"/> plays at the target: the trainer is done.</summary>
    public static bool IsDone(SpeedTrainerPlan plan, int pass) => pass > TotalPasses(plan);

    /// <summary>Which pass at its speed pass <paramref name="pass"/> is, from 1; at the target, the passes played there.</summary>
    public static int PassInStep(SpeedTrainerPlan plan, int pass)
    {
        pass = Math.Max(1, pass);
        int total = TotalPasses(plan);
        return pass > total ? pass - total : (pass - 1) % Math.Max(1, plan.Every) + 1;
    }

    /// <summary>Passes until the target, counting pass <paramref name="pass"/> itself; 0 once at the target.</summary>
    public static int PassesLeft(SpeedTrainerPlan plan, int pass) => Math.Max(0, TotalPasses(plan) - Math.Max(1, pass) + 1);

    /// <summary>
    /// The pass of the whole run (from 1) that a snapshot's <see cref="PlayerTrainer"/> block describes: the inverse of
    /// <see cref="PassInStep"/> and <see cref="PassesLeft"/>.
    /// </summary>
    public static int RunPass(SpeedTrainerPlan plan, int passInStep, int passesLeft, bool done) =>
        done ? TotalPasses(plan) + Math.Max(1, passInStep) : Math.Max(1, TotalPasses(plan) - Math.Max(0, passesLeft) + 1);

    /// <summary>The speed of the step after the one pass <paramref name="pass"/> plays in, in percent, or null at the target.</summary>
    public static int? NextSpeed(SpeedTrainerPlan plan, int pass)
    {
        if (IsDone(plan, pass)) return null;
        int every = Math.Max(1, plan.Every);
        return SpeedAtPass(plan, ((Math.Max(1, pass) - 1) / every + 1) * every + 1);
    }

    /// <summary>
    /// How long the plan plays before it reaches its target with a loop <paramref name="loopSeconds"/> long, in seconds
    /// heard: each pass lasts the loop's length divided by its speed (the sheet's "about 2 minutes").
    /// </summary>
    public static double SecondsToTarget(SpeedTrainerPlan plan, double loopSeconds)
    {
        if (loopSeconds <= 0) return 0;
        double total = 0;
        for (int pass = 1, n = TotalPasses(plan); pass <= n; pass++) total += loopSeconds * 100.0 / Math.Max(1, SpeedAtPass(plan, pass));
        return total;
    }

    /// <summary>Every speed the plan plays, in order, from the start to the target (the app's preview).</summary>
    public static IReadOnlyList<int> Speeds(SpeedTrainerPlan plan)
    {
        int steps = Steps(plan);
        var speeds = new int[steps + 1];
        for (int i = 0; i <= steps; i++) speeds[i] = SpeedAtPass(plan, i * Math.Max(1, plan.Every) + 1);
        return speeds;
    }

    /// <summary>
    /// How far ahead of the heard frame (source frames) a change of speed has to be made to be heard at that frame: the
    /// device's latency, plus, when the time stretcher runs before and after the change, what its output side holds. A
    /// new speed reaches the stretcher's next block at once, but what it has already made, and what the device holds,
    /// still play at the old speed. <see cref="PlaybackClock.HeldFrames"/> counts both sides of the stretcher, and
    /// Signalsmith Stretch's input and output latencies are each about half a block, so the output side is taken as half
    /// of it. Entering or leaving the stretcher (to or from 100 % without a transpose) takes effect at the frame being
    /// heard, so only the device's latency counts then.
    /// </summary>
    public static long ChangeLead(PlaybackClock clock, int sampleRate, bool stretchedAfter)
    {
        double speed = clock.Speed > 0 ? clock.Speed : 1.0;
        double lead = Math.Max(0, clock.OutputLatencySeconds) * sampleRate * speed;
        if (stretchedAfter && clock.HeldFrames > 0) lead += clock.HeldFrames / 2;
        return (long)Math.Round(lead);
    }
}
