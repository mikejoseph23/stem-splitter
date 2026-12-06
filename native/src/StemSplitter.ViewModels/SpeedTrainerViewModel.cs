using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StemSplitter.Core.Player;
using StemSplitter.ViewModels.Commands;
using StemSplitter.ViewModels.Display;
using StemSplitter.ViewModels.Localization;
using StemSplitter.ViewModels.State;

namespace StemSplitter.ViewModels;

/// <summary>What one bar of the sheet's staircase shows.</summary>
public enum TrainerStairState
{
    /// <summary>A pass still to come.</summary>
    Ahead,

    /// <summary>A pass already heard.</summary>
    Heard,

    /// <summary>The pass playing now.</summary>
    Playing,
}

/// <summary>One pass of the plan in the sheet's staircase: its speed, its height in the well, and whether it has been heard.</summary>
/// <param name="Percent">The pass's speed, in percent.</param>
/// <param name="Height">The bar's height in pixels (the slowest pass is the shortest).</param>
/// <param name="State">Heard, playing or still to come.</param>
public sealed record TrainerStair(int Percent, double Height, TrainerStairState State)
{
    /// <summary>Heard (lit in the loop's blue, dimmed).</summary>
    public bool IsHeard => State == TrainerStairState.Heard;

    /// <summary>Playing now (lit in full).</summary>
    public bool IsPlaying => State == TrainerStairState.Playing;
}

/// <summary>
/// The speed trainer sheet (Practice > Speed Trainer…, the waveform's menu, a right-click on the speed readout). It reads
/// as one sentence, "from 70 % to 100 %, up 5 % every 2 passes", over a staircase of the plan's passes and a one-line
/// preview, all from the core's <see cref="SpeedTrainer"/> rules. Start runs <c>trainer.set</c> on the loop (turning
/// the loop on and playing it), Stop runs <c>trainer.stop</c>. With no loop it explains, offers a 4-bar loop from the
/// playhead where there is a grid, and Start waits. While the trainer runs the values are locked and the passes heard
/// so far are lit.
/// </summary>
public sealed partial class SpeedTrainerViewModel : ObservableObject
{
    /// <summary>The shortest bar of the staircase, in pixels.</summary>
    public const double StairMin = 6;

    /// <summary>The tallest bar of the staircase, in pixels.</summary>
    public const double StairMax = 52;

    private readonly BusClient _bus;
    private readonly Func<int, Task> _loopBars;
    private readonly Func<Task> _play;
    private LoopSnapshot? _loop;
    private TrainerSnapshot? _trainer;
    private bool _usable;
    private bool _hasGrid;

    /// <param name="bus">The command bus.</param>
    /// <param name="loopBars">Sets a loop of that many bars from the playhead (the window's own preset, with its error handling).</param>
    /// <param name="play">Plays the loop from its start when nothing is playing (after Start).</param>
    public SpeedTrainerViewModel(BusClient bus, Func<int, Task> loopBars, Func<Task> play)
    {
        _bus = bus;
        _loopBars = loopBars;
        _play = play;
    }

    [ObservableProperty]
    private bool _isOpen;

    // ---------------------------------------------------------------- the four values

    /// <summary>The first speed, in percent.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DirectionText))]
    private int _start = SpeedTrainer.DefaultStart;

    /// <summary>The step, in percent.</summary>
    [ObservableProperty]
    private int _step = SpeedTrainer.DefaultStep;

    /// <summary>Passes at each speed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PassesWord))]
    private int _every = SpeedTrainer.DefaultEvery;

    /// <summary>The last speed, in percent.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DirectionText))]
    private int _target = SpeedTrainer.DefaultTarget;

    partial void OnStartChanged(int value) => Changed();
    partial void OnStepChanged(int value) => Changed();
    partial void OnEveryChanged(int value) => Changed();
    partial void OnTargetChanged(int value) => Changed();

    // A new plan: an earlier refusal no longer applies.
    private void Changed()
    {
        _refusal = null;
        Refresh();
    }

    /// <summary>The plan the values make.</summary>
    public SpeedTrainerPlan Plan => new(Start, Step, Every, Target);

    /// <summary>"Up" (the target is faster) or "Down", the second sentence's first word.</summary>
    public string DirectionText => UiText.Get(Target < Start ? "Trainer.Down" : "Trainer.Up");

    /// <summary>"pass" or "passes" after the count.</summary>
    public string PassesWord => UiText.Plural("Trainer.PassesWord", Every);

    private bool Editable => !IsRunning;

    private bool CanStartDown => Editable && Start - SpeedTrainer.GridPercent >= SpeedTrainer.MinPercent;
    private bool CanStartUp => Editable && Start + SpeedTrainer.GridPercent <= SpeedTrainer.MaxPercent;
    private bool CanTargetDown => Editable && Target - SpeedTrainer.GridPercent >= SpeedTrainer.MinPercent;
    private bool CanTargetUp => Editable && Target + SpeedTrainer.GridPercent <= SpeedTrainer.MaxPercent;
    private bool CanStepDown => Editable && Step - SpeedTrainer.GridPercent >= SpeedTrainer.MinStep;
    private bool CanStepUp => Editable && Step + SpeedTrainer.GridPercent <= SpeedTrainer.MaxStep;
    private bool CanEveryDown => Editable && Every > SpeedTrainer.MinEvery;
    private bool CanEveryUp => Editable && Every < SpeedTrainer.MaxEvery;

    [RelayCommand(CanExecute = nameof(CanStartDown))]
    private void StartDown() => Start -= SpeedTrainer.GridPercent;

    [RelayCommand(CanExecute = nameof(CanStartUp))]
    private void StartUp() => Start += SpeedTrainer.GridPercent;

    [RelayCommand(CanExecute = nameof(CanTargetDown))]
    private void TargetDown() => Target -= SpeedTrainer.GridPercent;

    [RelayCommand(CanExecute = nameof(CanTargetUp))]
    private void TargetUp() => Target += SpeedTrainer.GridPercent;

    [RelayCommand(CanExecute = nameof(CanStepDown))]
    private void StepDown() => Step -= SpeedTrainer.GridPercent;

    [RelayCommand(CanExecute = nameof(CanStepUp))]
    private void StepUp() => Step += SpeedTrainer.GridPercent;

    [RelayCommand(CanExecute = nameof(CanEveryDown))]
    private void EveryDown() => Every--;

    [RelayCommand(CanExecute = nameof(CanEveryUp))]
    private void EveryUp() => Every++;

    // ---------------------------------------------------------------- state from the player

    /// <summary>The trainer is running on the loop (the values are locked; Stop and Close replace Cancel and Start).</summary>
    [ObservableProperty]
    private bool _isRunning;

    /// <summary>The trainer has reached its target and stays there.</summary>
    [ObservableProperty]
    private bool _isDone;

    /// <summary>A loop is set (on or off).</summary>
    [ObservableProperty]
    private bool _hasLoop;

    /// <summary>Under the title: the loop ("Loop 1:25 to 1:33, 4 bars") or "No loop set".</summary>
    [ObservableProperty]
    private string _subtitle = UiText.Get("Trainer.NoLoop");

    /// <summary>The no-loop well shows (no loop, not running).</summary>
    [ObservableProperty]
    private bool _showNoLoop;

    /// <summary>The well's sentence: what the trainer does and how to give it a loop.</summary>
    [ObservableProperty]
    private string _noLoopText = UiText.Get("Trainer.ExplainNoGrid");

    /// <summary>"Loop 4 bars from here" is offered (no loop, and a grid to count bars on).</summary>
    [ObservableProperty]
    private bool _canLoopFromHere;

    /// <summary>The staircase: one bar per pass to the target, then the passes at the target.</summary>
    [ObservableProperty]
    private IReadOnlyList<TrainerStair> _stairs = [];

    /// <summary>The preview's range, in bold: "70 → 100 %".</summary>
    [ObservableProperty]
    private string _previewRange = string.Empty;

    /// <summary>The rest of the preview: "in 12 passes, about 2 minutes".</summary>
    [ObservableProperty]
    private string _previewDetail = string.Empty;

    /// <summary>The footer's line: the progress while running, else why Start waits, else what stops the trainer.</summary>
    [ObservableProperty]
    private string _footerText = string.Empty;

    /// <summary>The footer's line is a refusal (it reads in the warning colour).</summary>
    [ObservableProperty]
    private bool _isFooterWarning;

    /// <summary>The left footer button: "Close" while running, else "Cancel".</summary>
    [ObservableProperty]
    private string _dismissText = UiText.Get("Trainer.Cancel");

    /// <summary>The last refusal from <c>trainer.set</c> (no time stretch, the loop went away), shown inline until a value or the loop changes.</summary>
    private string? _refusal;

    /// <summary>
    /// Maps the player's state onto the sheet. <paramref name="usable"/>: a track is open in file mode;
    /// <paramref name="hasGrid"/>: a trusted grid to count bars on.
    /// </summary>
    public void Apply(LoopSnapshot? loop, TrainerSnapshot? trainer, bool usable, bool hasGrid)
    {
        if (Equals(loop, _loop) && Equals(trainer, _trainer) && usable == _usable && hasGrid == _hasGrid) return;
        if (!Equals(loop, _loop)) _refusal = null;
        _loop = loop;
        _trainer = trainer;
        _usable = usable;
        _hasGrid = hasGrid;
        if (trainer is { On: true } t)
        {
            // A running trainer shows its own plan (it may have been started from the CLI or MCP).
            Start = t.Start;
            Step = t.Step;
            Every = t.Every;
            Target = t.Target;
        }
        Refresh();
    }

    private void Refresh()
    {
        var running = _trainer is { On: true };
        IsRunning = running;
        IsDone = running && _trainer!.Done;
        HasLoop = _loop is not null;
        // Snapped edges sit a few milliseconds before their beat: rounded to a tenth, a loop from 0:10 reads "0:10", not "0:09".
        Subtitle = _loop switch
        {
            { Bars: > 0 and var bars } l => UiText.Format("Trainer.LoopBars", Format.Time(Math.Round(l.Start, 1)), Format.Time(Math.Round(l.End, 1)), UiText.Plural("Main.LoopBars", bars)),
            { } l => UiText.Format("Trainer.LoopTimes", Format.Time(Math.Round(l.Start, 1)), Format.Time(Math.Round(l.End, 1))),
            _ => UiText.Get("Trainer.NoLoop"),
        };
        ShowNoLoop = _loop is null && !running;
        CanLoopFromHere = _loop is null && _hasGrid && _usable;
        NoLoopText = UiText.Get(CanLoopFromHere ? "Trainer.Explain" : "Trainer.ExplainNoGrid");
        DismissText = UiText.Get(running ? "Trainer.Close" : "Trainer.Cancel");

        var plan = Plan;
        var problem = SpeedTrainer.Problem(plan);
        Stairs = BuildStairs(plan, running ? _trainer : null);
        PreviewRange = UiText.Format("Trainer.PreviewRange", plan.Start, plan.Target);
        int passes = SpeedTrainer.TotalPasses(plan);
        double loopSeconds = _loop is { } lp ? lp.End - lp.Start : 0;
        PreviewDetail = problem is not null ? string.Empty
            : loopSeconds > 0 ? UiText.Plural("Trainer.PassesAndTime", passes, AboutTime(SpeedTrainer.SecondsToTarget(plan, loopSeconds)))
            : UiText.Plural("Trainer.Passes", passes);

        string? warning = _refusal ?? (problem is null ? null : UiText.Core(problem));
        IsFooterWarning = !running && warning is not null;
        FooterText = running ? Progress(_trainer!) ?? string.Empty
            : warning
            ?? (_loop is null ? UiText.Get("Trainer.NeedsLoop")
            : _loop.On ? UiText.Get("Trainer.Hint")
            : UiText.Get("Trainer.TurnsLoopOn"));

        StartDownCommand.NotifyCanExecuteChanged();
        StartUpCommand.NotifyCanExecuteChanged();
        TargetDownCommand.NotifyCanExecuteChanged();
        TargetUpCommand.NotifyCanExecuteChanged();
        StepDownCommand.NotifyCanExecuteChanged();
        StepUpCommand.NotifyCanExecuteChanged();
        EveryDownCommand.NotifyCanExecuteChanged();
        EveryUpCommand.NotifyCanExecuteChanged();
        StartTrainingCommand.NotifyCanExecuteChanged();
        StopTrainingCommand.NotifyCanExecuteChanged();
        LoopFromHereCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The staircase for <paramref name="plan"/>, with the passes heard so far lit when <paramref name="running"/> is given.</summary>
    public static IReadOnlyList<TrainerStair> BuildStairs(SpeedTrainerPlan plan, TrainerSnapshot? running)
    {
        int every = Math.Max(1, plan.Every);
        int count = SpeedTrainer.TotalPasses(plan) + every; // to the target, then the target itself
        int lo = Math.Min(plan.Start, plan.Target), hi = Math.Max(plan.Start, plan.Target);
        int now = running is { } t ? SpeedTrainer.RunPass(plan, t.Pass, t.PassesLeft, t.Done) : 0;
        if (running is { Done: true }) now = Math.Min(now, count); // past the last bar: the target's bars stay lit
        var stairs = new TrainerStair[count];
        for (int i = 0; i < count; i++)
        {
            int pass = i + 1;
            int percent = SpeedTrainer.SpeedAtPass(plan, pass);
            double height = hi > lo ? StairMin + (StairMax - StairMin) * (percent - lo) / (hi - lo) : StairMin;
            var state = now == 0 ? TrainerStairState.Ahead
                : pass < now ? TrainerStairState.Heard
                : pass == now || (running!.Done && pass > SpeedTrainer.TotalPasses(plan)) ? TrainerStairState.Playing
                : TrainerStairState.Ahead;
            stairs[i] = new TrainerStair(percent, Math.Round(height, 1), state);
        }
        return stairs;
    }

    /// <summary>"about 2 minutes", "about 45 seconds".</summary>
    private static string AboutTime(double seconds)
    {
        if (seconds < 60)
        {
            int s = Math.Max(5, (int)Math.Round(seconds / 5) * 5);
            return UiText.Plural("Trainer.AboutSeconds", s);
        }
        int minutes = Math.Max(1, (int)Math.Round(seconds / 60));
        return UiText.Plural("Trainer.AboutMinutes", minutes);
    }

    /// <summary>The progress line: "Pass 2 of 2 at 75 %, next 80 %", or "At 100 % since pass 13" once done; null when not running.</summary>
    public static string? Progress(TrainerSnapshot? trainer)
    {
        if (trainer is not { On: true } t) return null;
        var plan = new SpeedTrainerPlan(t.Start, t.Step, t.Every, t.Target);
        int pass = SpeedTrainer.RunPass(plan, t.Pass, t.PassesLeft, t.Done);
        if (t.Done) return UiText.Format("Trainer.Done", t.Target, SpeedTrainer.TotalPasses(plan) + 1);
        return UiText.Format("Trainer.Running", t.Pass, t.Every, SpeedTrainer.SpeedAtPass(plan, pass), SpeedTrainer.NextSpeed(plan, pass) ?? t.Target);
    }

    /// <summary>The speed readout's tooltip while training: where it is, and what a click on the number does; null when not running.</summary>
    public static string? ReadoutTip(TrainerSnapshot? trainer)
    {
        if (trainer is not { On: true } t) return null;
        var plan = new SpeedTrainerPlan(t.Start, t.Step, t.Every, t.Target);
        int pass = SpeedTrainer.RunPass(plan, t.Pass, t.PassesLeft, t.Done);
        var line = t.Done
            ? UiText.Format("Main.TrainerDoneTip", t.Target, SpeedTrainer.TotalPasses(plan) + 1)
            : UiText.Format("Main.TrainerTip", t.Pass, t.Every, SpeedTrainer.SpeedAtPass(plan, pass), SpeedTrainer.NextSpeed(plan, pass) ?? t.Target);
        return line + Environment.NewLine + UiText.Get("Main.TrainerStopHint");
    }

    // ---------------------------------------------------------------- actions

    /// <summary>Opens the sheet on the plan last used (the running trainer's while it runs).</summary>
    public async Task Open()
    {
        _refusal = null;
        if (_trainer is not { On: true })
        {
            var settings = await _bus.RunAsync<UiSettings>(UiCommandNames.SettingsGet);
            if (settings.Ok && settings.Value!.Trainer is { } saved)
            {
                Start = saved.Start;
                Step = saved.Step;
                Every = saved.Every;
                Target = saved.Target;
            }
        }
        Refresh();
        IsOpen = true;
    }

    /// <summary>Closes the sheet (Cancel, Close, the x, Esc, the scrim); a running trainer keeps running.</summary>
    [RelayCommand]
    public void Close() => IsOpen = false;

    private bool CanStartTraining => _usable && _loop is not null && !IsRunning && SpeedTrainer.Problem(Plan) is null;

    /// <summary>
    /// Starts the trainer on the loop: turns the loop on if it is off, runs <c>trainer.set</c>, closes the sheet and plays
    /// the loop. A refusal stays in the sheet, in the footer.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanStartTraining))]
    public async Task StartTraining()
    {
        if (_loop is { On: false } && await _bus.RunAsync(UiCommandNames.LoopToggle, new { on = true }) is { } loopError)
        {
            Refuse(loopError);
            return;
        }
        if (await _bus.RunAsync(UiCommandNames.TrainerSet, new { start = Start, step = Step, every = Every, target = Target }) is { } error)
        {
            Refuse(error);
            return;
        }
        IsOpen = false;
        await _play();
    }

    private void Refuse(string sentence)
    {
        _refusal = sentence;
        Refresh();
    }

    /// <summary>Stops the trainer; the speed stays where it is. The sheet stays open, back on its values.</summary>
    [RelayCommand(CanExecute = nameof(IsRunning))]
    public async Task StopTraining()
    {
        if (await _bus.RunAsync(UiCommandNames.TrainerStop) is { } error) Refuse(error);
    }

    /// <summary>"Loop 4 bars from here": a 4-bar loop from the bar at the playhead; the sheet then reads it.</summary>
    [RelayCommand(CanExecute = nameof(CanLoopFromHere))]
    public Task LoopFromHere() => _loopBars(4);
}
