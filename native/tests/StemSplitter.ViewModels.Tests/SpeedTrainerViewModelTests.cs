#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using PlaybackSpeed = StemSplitter.Core.Player.PlaybackSpeed;
using SpeedTrainer = StemSplitter.Core.Player.SpeedTrainer;
using StemSplitter.ViewModels.Commands;
using StemSplitter.ViewModels.Mock;
using StemSplitter.ViewModels.State;

namespace StemSplitter.ViewModels.Tests;

/// <summary>
/// The speed trainer sheet and the speed readout while training (B9), against <see cref="MockSession"/>: the four values
/// and their limits, the preview from the core's plan, the no-loop state, Start and Stop, the readout's mark, tooltip,
/// step highlight and click, and refusals shown in the sheet.
/// </summary>
public class SpeedTrainerViewModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static async Task<(MockSession Mock, MainWindowViewModel Vm)> Loaded(MockScenario? scenario = null)
    {
        var mock = new MockSession(scenario ?? new MockScenario { SeparationSpeed = 200 }, () => Now);
        var vm = new MainWindowViewModel(mock, mock, new ImmediateDispatcher(), mock.Scenario, () => Now, gainInterval: TimeSpan.Zero);
        await vm.InitializeAsync();
        await vm.OpenPath("/music/Practice Track.mp3");
        mock.Advance(1.5);
        await vm.GridFetch;
        return (mock, vm);
    }

    /// <summary>A 4-bar loop (8 s at the mock's 120 bpm) from 10 s.</summary>
    private static async Task<(MockSession Mock, MainWindowViewModel Vm)> Looped(MockScenario? scenario = null)
    {
        var (mock, vm) = await Loaded(scenario);
        await vm.SeekTo(10.2);
        await vm.LoopBars(4);
        Assert.Equal(4, mock.Current.Loop!.Bars);
        return (mock, vm);
    }

    /// <summary>Plays in small steps (as frames would) until the speed changes; returns the new speed in percent.</summary>
    private static int PlayUntilTheSpeedChanges(MockSession mock, MainWindowViewModel vm)
    {
        var before = mock.Current.Speed;
        for (int i = 0; i < 2000 && mock.Current.Speed == before; i++)
        {
            mock.Advance(0.05);
            vm.OnFrame(0.05);
        }
        Assert.NotEqual(before, mock.Current.Speed);
        return PlaybackSpeed.ToPercent(mock.Current.Speed);
    }

    [Fact]
    public async Task The_sheet_opens_on_the_saved_plan_and_each_value_stays_in_its_range()
    {
        var (_, vm) = await Looped();
        await vm.OpenSpeedTrainer();
        var t = vm.Trainer;
        Assert.True(t.IsOpen);
        Assert.Equal((70, 5, 2, 100), (t.Start, t.Step, t.Every, t.Target));
        Assert.Equal("Up", t.DirectionText);
        Assert.Equal("passes", t.PassesWord);

        while (t.StartDownCommand.CanExecute(null)) t.StartDownCommand.Execute(null);
        Assert.Equal(SpeedTrainer.MinPercent, t.Start);
        while (t.TargetUpCommand.CanExecute(null)) t.TargetUpCommand.Execute(null);
        Assert.Equal(SpeedTrainer.MaxPercent, t.Target);
        while (t.StepUpCommand.CanExecute(null)) t.StepUpCommand.Execute(null);
        Assert.Equal(15, t.Step);
        while (t.StepDownCommand.CanExecute(null)) t.StepDownCommand.Execute(null);
        Assert.Equal(5, t.Step);
        while (t.EveryUpCommand.CanExecute(null)) t.EveryUpCommand.Execute(null);
        Assert.Equal(8, t.Every);
        while (t.EveryDownCommand.CanExecute(null)) t.EveryDownCommand.Execute(null);
        Assert.Equal(1, t.Every);
        Assert.Equal("pass", t.PassesWord);
    }

    [Fact]
    public async Task A_start_equal_to_the_target_says_why_and_a_start_above_it_steps_down()
    {
        var (_, vm) = await Looped();
        await vm.OpenSpeedTrainer();
        var t = vm.Trainer;
        t.Start = 100;
        Assert.True(t.IsFooterWarning);
        Assert.Equal("The start and target speeds are the same, so there is nothing to train.", t.FooterText);
        Assert.False(t.StartTrainingCommand.CanExecute(null));
        Assert.Equal(string.Empty, t.PreviewDetail);

        t.StartUpCommand.Execute(null); // 105 to 100: down
        Assert.Equal("Down", t.DirectionText);
        Assert.False(t.IsFooterWarning);
        Assert.True(t.StartTrainingCommand.CanExecute(null));
        Assert.Equal("105 → 100 %", t.PreviewRange);
    }

    [Fact]
    public async Task The_preview_is_the_cores_plan_one_bar_per_pass_timed_on_the_loop()
    {
        var (_, vm) = await Looped();
        await vm.OpenSpeedTrainer();
        var t = vm.Trainer;
        Assert.Equal("Loop 0:10 to 0:18, 4 bars", t.Subtitle);
        Assert.Equal("70 → 100 %", t.PreviewRange);
        Assert.Equal("in 12 passes, about 2 minutes", t.PreviewDetail); // 12 passes of 8 s at 70 to 95 %: 116 s
        Assert.Equal("Stops if you change the speed, clear the loop or open another song.", t.FooterText);

        // 12 passes to the target, then 2 at it; heights climb with the speed, none lit before it runs.
        Assert.Equal(14, t.Stairs.Count);
        Assert.Equal(new[] { 70, 70, 75, 75, 80, 80, 85, 85, 90, 90, 95, 95, 100, 100 }, t.Stairs.Select(s => s.Percent));
        Assert.Equal(SpeedTrainerViewModel.StairMin, t.Stairs[0].Height);
        Assert.Equal(SpeedTrainerViewModel.StairMax, t.Stairs[^1].Height);
        Assert.All(t.Stairs, s => Assert.Equal(TrainerStairState.Ahead, s.State));

        t.StepUpCommand.Execute(null); // 10 %: 70, 80, 90, 100
        Assert.Equal("in 6 passes, about 1 minute", t.PreviewDetail);
        Assert.Equal(8, t.Stairs.Count);
    }

    [Fact]
    public async Task With_no_loop_the_sheet_explains_offers_four_bars_from_here_and_Start_waits()
    {
        var (mock, vm) = await Loaded();
        await vm.SeekTo(20.2);
        await vm.OpenSpeedTrainer();
        var t = vm.Trainer;
        Assert.Equal("No loop set", t.Subtitle);
        Assert.True(t.ShowNoLoop);
        Assert.False(t.HasLoop);
        Assert.True(t.CanLoopFromHere);
        Assert.Equal("Needs a loop.", t.FooterText);
        Assert.False(t.StartTrainingCommand.CanExecute(null));
        Assert.Equal("in 12 passes", t.PreviewDetail); // nothing to time it on

        await t.LoopFromHereCommand.ExecuteAsync(null);
        Assert.Equal(4, mock.Current.Loop!.Bars);
        Assert.True(t.IsOpen);
        Assert.True(t.HasLoop);
        Assert.False(t.ShowNoLoop);
        Assert.StartsWith("Loop 0:20 to 0:28", t.Subtitle);
        Assert.True(t.StartTrainingCommand.CanExecute(null));
    }

    [Fact]
    public async Task With_no_steady_beat_the_no_loop_state_has_only_the_sentence()
    {
        var (_, vm) = await Loaded(new MockScenario { SeparationSpeed = 200, NoSteadyBeat = true });
        await vm.OpenSpeedTrainer();
        Assert.False(vm.Trainer.CanLoopFromHere);
        Assert.False(vm.Trainer.LoopFromHereCommand.CanExecute(null));
        Assert.Equal("The trainer repeats a loop and speeds it up a step at a time. Set a loop with I and O.", vm.Trainer.NoLoopText);
    }

    [Fact]
    public async Task Start_closes_the_sheet_plays_the_loop_and_the_readout_carries_the_mark_and_the_pass()
    {
        var (mock, vm) = await Looped();
        await vm.OpenSpeedTrainer();
        await vm.Trainer.StartTrainingCommand.ExecuteAsync(null);

        Assert.False(vm.Trainer.IsOpen);
        Assert.Equal(PlayerStatus.Playing, mock.Current.Status);
        Assert.Equal(70, PlaybackSpeed.ToPercent(mock.Current.Speed));
        Assert.Contains(UiCommandNames.TrainerSet, mock.Log);
        Assert.True(vm.IsTraining);
        Assert.False(vm.IsTrainerDone);
        Assert.Equal("Speed trainer: pass 1 of 2 at 70 %, next 75 %." + Environment.NewLine + "Click the number to stop the trainer.", vm.SpeedTip);
        Assert.Equal("Stop the speed trainer", vm.SpeedReadoutName);
        Assert.Equal(new UiTrainerPlan(70, 5, 2, 100), (await new BusClient(mock).RunAsync<UiSettings>(UiCommandNames.SettingsGet)).Value!.Trainer);

        // A step washes the readout for 0.6 s, then it is quiet again.
        Assert.Equal(75, PlayUntilTheSpeedChanges(mock, vm));
        Assert.True(vm.IsSpeedStepping);
        Assert.StartsWith("Speed trainer: pass 1 of 2 at 75 %, next 80 %.", vm.SpeedTip);
        vm.OnFrame(0.3);
        Assert.True(vm.IsSpeedStepping);
        vm.OnFrame(0.35);
        Assert.False(vm.IsSpeedStepping);

        // Opened while it runs: the values locked, the passes heard lit, the progress in the footer, Close and Stop.
        await vm.OpenSpeedTrainer();
        var t = vm.Trainer;
        Assert.True(t.IsRunning);
        Assert.False(t.StartUpCommand.CanExecute(null));
        Assert.False(t.StartTrainingCommand.CanExecute(null));
        Assert.True(t.StopTrainingCommand.CanExecute(null));
        Assert.Equal("Close", t.DismissText);
        Assert.Equal("Pass 1 of 2 at 75 %, next 80 %", t.FooterText);
        Assert.Equal(new[] { TrainerStairState.Heard, TrainerStairState.Heard, TrainerStairState.Playing, TrainerStairState.Ahead },
            t.Stairs.Take(4).Select(s => s.State));

        await t.StopTrainingCommand.ExecuteAsync(null);
        Assert.False(t.IsRunning);
        Assert.False(vm.IsTraining);
        Assert.Equal(75, PlaybackSpeed.ToPercent(mock.Current.Speed)); // stopping leaves the speed
        Assert.Equal("Cancel", t.DismissText);
    }

    [Fact]
    public async Task Clicking_the_number_stops_the_trainer_first_and_then_returns_to_normal_speed()
    {
        var (mock, vm) = await Looped();
        await vm.OpenSpeedTrainer();
        vm.Trainer.Start = 100;
        vm.Trainer.Target = 110; // at 100 % already: the click must still stop it
        await vm.Trainer.StartTrainingCommand.ExecuteAsync(null);
        Assert.True(vm.IsTraining);
        Assert.False(vm.IsSlowed);
        Assert.True(vm.ResetSpeedCommand.CanExecute(null));

        await vm.ResetSpeedCommand.ExecuteAsync(null);
        Assert.False(vm.IsTraining);
        Assert.Equal(100, PlaybackSpeed.ToPercent(mock.Current.Speed));
        Assert.Equal("Speed: slower or faster without changing the pitch. Click the number for normal speed.", vm.SpeedTip);
        Assert.Null(vm.SpeedReadoutName);
        Assert.False(vm.ResetSpeedCommand.CanExecute(null)); // nothing more to do at 100 %

        await vm.OpenSpeedTrainer();
        vm.Trainer.Start = 70;
        vm.Trainer.Target = 100;
        await vm.Trainer.StartTrainingCommand.ExecuteAsync(null);
        await vm.ResetSpeedCommand.ExecuteAsync(null); // first click: stops, stays at 70 %
        Assert.Equal(70, PlaybackSpeed.ToPercent(mock.Current.Speed));
        await vm.ResetSpeedCommand.ExecuteAsync(null); // second: 100 %
        Assert.Equal(100, PlaybackSpeed.ToPercent(mock.Current.Speed));
    }

    [Fact]
    public async Task A_speed_set_by_hand_stops_the_trainer_and_the_mark_goes_without_a_wash()
    {
        var (mock, vm) = await Looped();
        await vm.OpenSpeedTrainer();
        await vm.Trainer.StartTrainingCommand.ExecuteAsync(null);
        await vm.FasterCommand.ExecuteAsync(null);
        Assert.False(vm.IsTraining);
        Assert.False(vm.IsSpeedStepping);
        Assert.Equal(75, PlaybackSpeed.ToPercent(mock.Current.Speed));
    }

    [Fact]
    public async Task At_the_target_the_mark_turns_done_and_the_tooltip_says_since_when()
    {
        var (mock, vm) = await Looped();
        await vm.OpenSpeedTrainer();
        vm.Trainer.Start = 90;
        vm.Trainer.Every = 1;
        await vm.Trainer.StartTrainingCommand.ExecuteAsync(null);
        Assert.Equal(95, PlayUntilTheSpeedChanges(mock, vm));
        Assert.Equal(100, PlayUntilTheSpeedChanges(mock, vm));
        Assert.True(vm.IsTrainerDone);
        Assert.StartsWith("Speed trainer done: at 100 % since pass 3.", vm.SpeedTip);
        await vm.OpenSpeedTrainer();
        Assert.True(vm.Trainer.IsDone);
        Assert.Equal("At 100 % since pass 3", vm.Trainer.FooterText);
        Assert.All(vm.Trainer.Stairs.Take(2), s => Assert.Equal(TrainerStairState.Heard, s.State));
        Assert.Equal(TrainerStairState.Playing, vm.Trainer.Stairs[^1].State);
    }

    [Fact]
    public async Task A_loop_that_is_off_is_turned_on_by_Start()
    {
        var (mock, vm) = await Looped();
        await vm.ToggleLoop();
        Assert.False(mock.Current.Loop!.On);
        await vm.OpenSpeedTrainer();
        Assert.Equal("Start turns the loop on.", vm.Trainer.FooterText);
        await vm.Trainer.StartTrainingCommand.ExecuteAsync(null);
        Assert.True(mock.Current.Loop!.On);
        Assert.True(vm.IsTraining);
    }

    [Fact]
    public async Task A_refusal_stays_in_the_sheet_in_the_footer()
    {
        var (mock, vm) = await Looped(new MockScenario { SeparationSpeed = 200, NoTimeStretch = true });
        await vm.OpenSpeedTrainer();
        await vm.Trainer.StartTrainingCommand.ExecuteAsync(null);
        Assert.True(vm.Trainer.IsOpen);
        Assert.True(vm.Trainer.IsFooterWarning);
        Assert.Equal(StemSplitter.Core.Localization.CoreText.Get("Player.SpeedUnavailable"), vm.Trainer.FooterText);
        Assert.Null(mock.Current.Trainer);
        Assert.False(vm.HasAlert);

        vm.Trainer.EveryUpCommand.Execute(null); // a change of plan clears it
        Assert.False(vm.Trainer.IsFooterWarning);
    }

    [Fact]
    public async Task Another_song_or_a_cleared_loop_stops_the_trainer_and_the_mark_goes()
    {
        var (mock, vm) = await Looped();
        await vm.OpenSpeedTrainer();
        await vm.Trainer.StartTrainingCommand.ExecuteAsync(null);
        await vm.ClearLoop();
        Assert.False(vm.IsTraining);

        await vm.LoopBars(4);
        await vm.OpenSpeedTrainer();
        await vm.Trainer.StartTrainingCommand.ExecuteAsync(null);
        Assert.True(vm.IsTraining);
        await vm.OpenPath("/music/Another.mp3");
        Assert.False(vm.IsTraining);
        Assert.Null(mock.Current.Trainer);
    }
}
