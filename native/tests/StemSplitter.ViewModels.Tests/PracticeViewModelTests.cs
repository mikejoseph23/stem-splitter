#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Tempo;
using StemSplitter.ViewModels.Commands;
using StemSplitter.ViewModels.Display;
using StemSplitter.ViewModels.Mock;
using StemSplitter.ViewModels.State;

namespace StemSplitter.ViewModels.Tests;

/// <summary>
/// 2.1.0's practice surfaces in the view model (B8): the beat grid it fetches and the marks it thins out, the Practice
/// menu's items and when they are dimmed, the loop button's text, snapping while dragging, and the tempo corrections in
/// the count-in popover. Against <see cref="MockSession"/>, whose grid is a steady 120 bpm from 0.5 s, built and snapped
/// by the core's own code.
/// </summary>
public class PracticeViewModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
    private const double Lead = BeatSnap.LeadSeconds;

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

    private static PracticeItem Item(MainWindowViewModel vm, PracticeAction action) => vm.PracticeItems.Single(i => i.Action == action);

    // ---------------------------------------------------------------- the grid

    [Fact]
    public async Task The_grid_is_fetched_for_the_track_and_again_when_its_revision_moves()
    {
        var (mock, vm) = await Loaded();
        var first = vm.BeatGrid!;
        Assert.True(first.HasGrid);
        Assert.Equal(0.5, first.BeatSeconds, 6);
        Assert.Equal(0, first.Beats[0], 4); // the steady grid runs from the start, bar 1 on the beat at 0.5 s
        Assert.Equal(4, first.BeatsPerBar);
        var fetches = mock.Log.Count(n => n == UiCommandNames.TempoGrid);

        mock.Advance(1); // nothing about the grid changed
        await vm.GridFetch;
        Assert.Same(first, vm.BeatGrid);
        Assert.Equal(fetches, mock.Log.Count(n => n == UiCommandNames.TempoGrid));

        await vm.NudgeLater();
        await vm.GridFetch;
        Assert.NotSame(first, vm.BeatGrid);
        Assert.Equal(0.01, vm.BeatGrid!.Beats[0], 4);
    }

    [Fact]
    public void Marks_thin_out_to_groups_of_bars_with_every_fourth_major_and_skip_the_untrusted_break()
    {
        // A 3-minute song at 120 bpm: a beat is 0.5 s, a bar 2 s.
        var beats = Enumerable.Range(0, 360).Select(i => 0.5 + i * 0.5).ToArray();
        var bars = Enumerable.Range(0, 90).Select(i => i * 4).ToArray();
        var whole = BeatGuide.From(new UiTempoGrid(120, 0.9, 4, 1, beats, bars, 0, [[0, 180.5]]), 44100);

        // The default width (a 344 px waveform): a bar is 3.8 px, so marks every 2 bars, a major every 8.
        var marks = whole.Marks(344, 180.5);
        Assert.Equal(45, marks.Count);
        Assert.Equal(4.0, marks[1].Seconds - marks[0].Seconds, 6); // 2 bars apart
        Assert.True(marks[0].Major);
        Assert.False(marks[1].Major);
        Assert.True(marks[4].Major);
        Assert.All(marks.Zip(marks.Skip(1)), p => Assert.True((p.Second.Seconds - p.First.Seconds) / 180.5 * 344 >= BeatGuide.MinMarkSpacing));

        // Narrow (240 px): every 4 bars, a major every 16. Very wide (4000 px): beats, with the bar starts major.
        Assert.Equal(8.0, whole.Marks(240, 180.5)[1].Seconds - whole.Marks(240, 180.5)[0].Seconds, 6);
        var fine = whole.Marks(4000, 180.5);
        Assert.Equal(360, fine.Count);
        Assert.Equal(90, fine.Count(m => m.Major));

        // Patchy: nothing in the drumless break.
        var patchy = BeatGuide.From(new UiTempoGrid(120, 0.9, 4, 1, beats, bars, 0, [[0, 104], [120, 180.5]]), 44100);
        Assert.DoesNotContain(patchy.Marks(344, 180.5), m => m.Seconds > 104 && m.Seconds < 120);

        // No grid at all: nothing (as 2.0.1).
        var none = BeatGuide.From(new UiTempoGrid(null, 0, 4, 1, [], [], null, []), 44100);
        Assert.False(none.HasGrid);
        Assert.Empty(none.Marks(344, 180.5));
    }

    [Fact]
    public async Task A_dragged_edge_shows_where_the_player_puts_it_and_the_bypass_key_leaves_it_at_the_pointer()
    {
        var (mock, vm) = await Loaded();
        Assert.Equal(10 - Lead, vm.SnapPreview(10.2, free: false), 4);
        Assert.Equal(10.2, vm.SnapPreview(10.2, free: true), 6);

        await vm.SetLoop(new LoopRequest(10.2, 18.1));
        Assert.Equal(vm.SnapPreview(10.2, false), mock.Current.Loop!.Start, 4);
        Assert.Equal(vm.SnapPreview(18.1, false), mock.Current.Loop!.End, 4);
        Assert.Equal(4, mock.Current.Loop.Bars);

        // An edge drag sends only the end it moved: the start stays exactly where it is, even off the grid.
        await vm.SetLoop(new LoopRequest(10.33, 18.1, SnapStart: true, SnapEnd: false, Free: true));
        Assert.Equal(10.33, mock.Current.Loop!.Start, 4);
        await vm.SetLoop(new LoopRequest(10.33, 22.2, SnapStart: false, SnapEnd: true));
        Assert.Equal(10.33, mock.Current.Loop!.Start, 4);
        Assert.Equal(22 - Lead, mock.Current.Loop!.End, 4);

        // The drag readout's length: bars on the grid, seconds with the bypass key.
        Assert.Equal("4 bars", BeatGuide.LengthText(vm.BeatGrid, 10 - Lead, 18 - Lead, free: false));
        Assert.Equal("7.5 s", BeatGuide.LengthText(vm.BeatGrid, 10.2, 17.7, free: true));
    }

    // ---------------------------------------------------------------- the Practice menu

    [Fact]
    public async Task The_Practice_menu_is_one_list_in_order_and_says_why_items_are_dimmed()
    {
        var mock = new MockSession(new MockScenario { SeparationSpeed = 200 }, () => Now);
        var vm = new MainWindowViewModel(mock, mock, new ImmediateDispatcher(), mock.Scenario, () => Now, gainInterval: TimeSpan.Zero);
        Assert.Equal(["Loop 1 Bar", "Loop 2 Bars", "Loop 4 Bars", "Loop 8 Bars", "Halve Loop", "Double Loop", "Move Loop Back", "Move Loop Forward",
            "Clear Loop", "Snap to Beats", "Snap to Bars", "Snap Off", "Speed Trainer…"], vm.PracticeItems.Select(i => i.Header));
        Assert.Equal([PracticeAction.HalveLoop, PracticeAction.SnapToBeats, PracticeAction.SpeedTrainer],
            vm.PracticeItems.Where(i => i.SeparatorBefore).Select(i => i.Action));

        // No song: everything that needs one is dimmed and says so; the snap choice is a setting and stays.
        Assert.Equal("Open a song first.", vm.PracticeReason);
        Assert.False(Item(vm, PracticeAction.Loop4Bars).IsEnabled);
        Assert.Equal("Open a song first.", Item(vm, PracticeAction.Loop4Bars).Tip);
        Assert.False(Item(vm, PracticeAction.SpeedTrainer).IsEnabled);
        Assert.True(Item(vm, PracticeAction.SnapToBars).IsEnabled);
        Assert.True(Item(vm, PracticeAction.SnapToBeats).IsChecked);

        // A song with a grid: the presets work; the loop items wait for a loop.
        await vm.OpenPath("/music/Practice Track.mp3");
        mock.Advance(1.5);
        await vm.GridFetch;
        Assert.Null(vm.PracticeReason);
        Assert.True(Item(vm, PracticeAction.Loop4Bars).IsEnabled);
        Assert.True(Item(vm, PracticeAction.Loop4Bars).Command.CanExecute(null));
        Assert.False(Item(vm, PracticeAction.HalveLoop).IsEnabled);
        Assert.Equal("Set a loop first, with I and O or a Shift-drag.", Item(vm, PracticeAction.ClearLoop).Tip);
        Assert.True(Item(vm, PracticeAction.SpeedTrainer).IsEnabled);

        await Item(vm, PracticeAction.Loop4Bars).Command.ExecuteAsync(null);
        Assert.True(Item(vm, PracticeAction.HalveLoop).IsEnabled);
        Assert.Null(Item(vm, PracticeAction.HalveLoop).Tip);

        // Live audio: nothing applies, and the menu says why.
        await vm.Live.StartSimulated("/music/fixture.wav");
        Assert.Equal(vm.PracticeReason, Item(vm, PracticeAction.Loop1Bar).Tip);
        Assert.Contains("live", vm.PracticeReason, StringComparison.OrdinalIgnoreCase);
        Assert.All(vm.PracticeItems, i => Assert.False(i.IsEnabled));
    }

    [Fact]
    public async Task With_no_steady_beat_the_presets_are_dimmed_and_loops_follow_the_marks()
    {
        var (mock, vm) = await Loaded(new MockScenario { SeparationSpeed = 200, NoSteadyBeat = true });
        Assert.False(vm.BeatGrid!.HasGrid);
        Assert.Equal("No steady beat found. Loops follow your marks.", vm.PracticeReason);
        Assert.False(Item(vm, PracticeAction.Loop1Bar).IsEnabled);
        Assert.Equal(vm.PracticeReason, Item(vm, PracticeAction.Loop8Bars).Tip);

        await vm.SeekTo(10.2);
        vm.HandleShortcut(Shortcut.LoopStart);
        await vm.SeekTo(14.3);
        vm.HandleShortcut(Shortcut.LoopEnd);
        Assert.Equal(new LoopSnapshot(10.2, 14.3, true), mock.Current.Loop);
        Assert.Equal("0:10 to 0:14", vm.LoopText);
        Assert.True(Item(vm, PracticeAction.DoubleLoop).IsEnabled); // halve, double and move work in seconds
    }

    [Fact]
    public async Task With_no_steady_beat_the_preset_keys_say_why_and_make_no_loop()
    {
        var (mock, vm) = await Loaded(new MockScenario { SeparationSpeed = 200, NoSteadyBeat = true });
        await vm.SeekTo(10.2);

        Assert.True(vm.HandleShortcut(Shortcut.LoopBars, 4));
        await Task.Yield();
        Assert.Null(mock.Current.Loop);
        Assert.Contains("no steady beat", vm.AlertText, StringComparison.OrdinalIgnoreCase);

        vm.DismissAlert();
        Assert.True(vm.HandleShortcut(Shortcut.LoopForward)); // nothing to move yet: it says so
        await Task.Yield();
        Assert.Null(mock.Current.Loop);
        Assert.False(string.IsNullOrEmpty(vm.AlertText));
    }

    [Fact]
    public async Task Live_audio_takes_the_marks_and_the_trainer_away_the_keys_say_why_and_a_song_brings_them_back()
    {
        var (mock, vm) = await Loaded();
        await vm.SeekTo(10.2);
        await vm.LoopBars(4);
        await vm.OpenSpeedTrainer();
        await vm.Trainer.StartTrainingCommand.ExecuteAsync(null);
        Assert.True(vm.IsTraining);
        Assert.True(vm.BeatGrid!.HasGrid);

        await vm.Live.StartSimulated("/music/fixture.wav");
        Assert.Null(vm.BeatGrid); // no marks over live audio
        Assert.Null(vm.Tempo);
        Assert.False(vm.IsTraining); // the readout's mark goes
        Assert.False(vm.HasTempo);

        // Every practice key and the trainer say why, and nothing reaches the player.
        int loopCommands = mock.Log.Count(n => n.StartsWith("loop.", StringComparison.Ordinal));
        foreach (var (key, digit) in new[] { (Shortcut.LoopBars, 4), (Shortcut.LoopForward, 0), (Shortcut.LoopHalve, 0), (Shortcut.LoopStart, 0) })
        {
            vm.DismissAlert();
            Assert.True(vm.HandleShortcut(key, digit), $"{key} was not handled in live mode");
            await Task.Yield();
            Assert.Equal(StemSplitter.Core.Player.StemPlayer.LoopNotLive, vm.AlertText);
        }
        Assert.Equal(loopCommands, mock.Log.Count(n => n.StartsWith("loop.", StringComparison.Ordinal)));
        vm.DismissAlert();
        await vm.OpenSpeedTrainer();
        Assert.False(vm.Trainer.IsOpen);
        Assert.Equal(StemSplitter.Core.Player.StemPlayer.TrainerNotLive, vm.AlertText);

        // Back to a song: the grid is fetched again and the presets work; the trainer stays stopped.
        await vm.Live.Stop();
        await vm.OpenPath("/music/Practice Track.mp3");
        mock.Advance(1.5);
        await vm.GridFetch;
        Assert.True(vm.BeatGrid!.HasGrid);
        Assert.Null(vm.PracticeReason);
        Assert.True(Item(vm, PracticeAction.Loop4Bars).IsEnabled);
        Assert.False(vm.IsTraining);
    }

    [Fact]
    public async Task Presets_halve_double_move_and_clear_through_the_menu_and_the_keys()
    {
        var (mock, vm) = await Loaded();
        await vm.SeekTo(10.2);
        await Item(vm, PracticeAction.Loop4Bars).Command.ExecuteAsync(null);
        Assert.Contains(UiCommandNames.LoopBars, mock.Log);
        Assert.Equal("4 bars", vm.LoopText);
        var start = vm.Loop!.Start;

        Assert.True(vm.HandleShortcut(Shortcut.LoopHalve));
        Assert.Equal("2 bars", vm.LoopText);
        Assert.True(vm.HandleShortcut(Shortcut.LoopDouble));
        Assert.Equal("4 bars", vm.LoopText);
        Assert.True(vm.HandleShortcut(Shortcut.LoopForward));
        Assert.Equal(start + 8, vm.Loop!.Start, 4);
        Assert.True(vm.HandleShortcut(Shortcut.LoopBack));
        Assert.Equal(start, vm.Loop!.Start, 4);
        Assert.True(vm.HandleShortcut(Shortcut.LoopBars, 2));
        Assert.Equal("2 bars", vm.LoopText);
        Assert.False(vm.HandleShortcut(Shortcut.LoopBars, 3)); // only 1, 2, 4 and 8

        await Item(vm, PracticeAction.ClearLoop).Command.ExecuteAsync(null);
        Assert.Null(vm.Loop);
        Assert.Equal("Loop", vm.LoopText);
    }

    [Fact]
    public async Task The_snap_choice_is_a_setting_the_radio_items_change_and_I_and_O_follow()
    {
        var (mock, vm) = await Loaded();
        await Item(vm, PracticeAction.SnapToBars).Command.ExecuteAsync(null);
        Assert.Equal(LoopSnap.Bar, vm.SnapMode);
        Assert.True(Item(vm, PracticeAction.SnapToBars).IsChecked);
        Assert.False(Item(vm, PracticeAction.SnapToBeats).IsChecked);
        Assert.Equal("bar", (await new BusClient(mock).RunAsync<UiSettings>(UiCommandNames.SettingsGet)).Value!.LoopSnap);

        await vm.SeekTo(11.8); // nearest bar start: 12.5 (bars every 2 s from 0.5)
        vm.HandleShortcut(Shortcut.LoopStart);
        Assert.Equal(12.5 - Lead, vm.Loop!.Start, 4);
        Assert.Equal(12.5 - Lead, vm.SnapPreview(11.6, free: false), 4);

        await Item(vm, PracticeAction.SnapOff).Command.ExecuteAsync(null);
        await vm.SeekTo(20.3);
        vm.HandleShortcut(Shortcut.LoopEnd);
        Assert.Equal(20.3, vm.Loop!.End, 4);

        // A new window reads the setting back.
        var again = new MainWindowViewModel(mock, mock, new ImmediateDispatcher(), mock.Scenario, () => Now, gainInterval: TimeSpan.Zero);
        await again.InitializeAsync();
        Assert.Equal(LoopSnap.Off, again.SnapMode);
        Assert.True(Item(again, PracticeAction.SnapOff).IsChecked);
    }

    [Fact]
    public async Task Speed_trainer_opens_the_trainer_sheet()
    {
        var (_, vm) = await Loaded();
        await Item(vm, PracticeAction.SpeedTrainer).Command.ExecuteAsync(null);
        Assert.True(vm.Trainer.IsOpen);
        Assert.True(vm.IsOverlayOpen);
        vm.CloseOverlays();
        Assert.False(vm.Trainer.IsOpen);
    }

    // ---------------------------------------------------------------- the count-in popover

    [Fact]
    public async Task Corrections_halve_and_double_once_nudge_in_10_ms_steps_and_use_detected_clears_them()
    {
        var (mock, vm) = await Loaded();
        Assert.True(vm.HasTempo);
        Assert.Null(vm.CorrectionTip);
        Assert.Equal("Detected from the drums (92 % sure).", vm.TempoSourceText);
        Assert.False(vm.IsTempoTapped);
        Assert.Equal("0 ms", vm.TempoNudgeText);
        Assert.True(vm.IsBeatsPerBar4);

        Assert.False(vm.IsTempoHalved);
        await vm.HalfTempo();
        Assert.Equal(60, mock.Current.Tempo!.Bpm);
        Assert.True(vm.IsTempoHalved); // lit from the snapshot's factor
        Assert.False(vm.IsTempoDoubled);
        await vm.DoubleTempo();
        Assert.Equal(120, mock.Current.Tempo!.Bpm);
        Assert.False(vm.IsTempoHalved);
        Assert.False(vm.IsTempoDoubled);
        await vm.DoubleTempo();
        Assert.Equal(240, mock.Current.Tempo!.Bpm);
        Assert.True(vm.IsTempoDoubled);
        Assert.Equal(TempoFactor.Double, mock.Current.Tempo!.Factor);
        Assert.Equal("Your grid. Detected: 120 bpm.", vm.TempoSourceText);
        Assert.True(vm.IsTempoTapped);

        await vm.NudgeLater();
        await vm.NudgeLater();
        Assert.Equal(20, mock.Current.Tempo!.NudgeMs);
        Assert.Equal("+20 ms", vm.TempoNudgeText);
        Assert.True(vm.IsNudged);
        await vm.NudgeEarlier();
        await vm.NudgeEarlier();
        await vm.NudgeEarlier();
        Assert.Equal("−10 ms", vm.TempoNudgeText);

        await vm.PickBeatsPerBar("3");
        Assert.Equal(3, mock.Current.Tempo!.BeatsPerBar);
        Assert.True(vm.IsBeatsPerBar3);
        await vm.SeekTo(30);
        await vm.BarStartsHere();
        Assert.True(vm.IsBarStartSet);

        await vm.UseDetectedTempo();
        Assert.Equal(new TempoSnapshot(120, TempoSource.Detected, TempoOrigin.Drums, 0.92, 4, 0.5, 0, mock.Current.Tempo!.Revision), mock.Current.Tempo);
        Assert.False(vm.IsBarStartSet);
        Assert.Equal("0 ms", vm.TempoNudgeText);
    }

    [Fact]
    public async Task A_typed_tempo_is_the_songs_tempo_and_halving_it_keeps_it_typed()
    {
        var (mock, vm) = await Loaded();
        await vm.SetCountInBpmFromText("96");
        Assert.Contains(UiCommandNames.TempoSet, mock.Log);
        Assert.Equal(96, mock.Current.Tempo!.Bpm);
        Assert.Equal("96", vm.CountInBpmText);
        await vm.HalfTempo();
        Assert.Equal(48, mock.Current.Tempo!.Bpm);
    }

    [Fact]
    public async Task With_no_tempo_the_corrections_wait_for_a_tap_and_the_source_line_explains_the_pre_roll()
    {
        var (_, vm) = await Loaded(new MockScenario { SeparationSpeed = 200, NoSteadyBeat = true });
        Assert.False(vm.HasTempo);
        Assert.Equal("Tap or type a tempo first.", vm.CorrectionTip);
        Assert.False(vm.HalfTempoCommand.CanExecute(null));
        Assert.False(vm.NudgeLaterCommand.CanExecute(null));
        Assert.False(vm.PickBeatsPerBarCommand.CanExecute("3"));
        Assert.Equal("No steady beat found, so play starts two seconds early instead of clicking.", vm.TempoSourceText);
        Assert.Equal("", vm.CountInBpmText); // the box shows its dash, not a tempo the song does not have

        await vm.SetCountInBpmFromText("100");
        Assert.True(vm.HasTempo);
        Assert.Equal("100", vm.CountInBpmText);
        Assert.True(vm.HalfTempoCommand.CanExecute(null));
        await vm.GridFetch;
        Assert.True(vm.BeatGrid!.HasGrid); // a typed tempo gets a phase: a grid to snap to
    }

    [Fact]
    public async Task The_source_line_names_the_other_parts_when_the_drums_were_too_weak()
    {
        var (_, vm) = await Loaded(new MockScenario { SeparationSpeed = 200, TempoFromOthers = true });
        Assert.Equal("Detected from the bass and other parts (71 % sure).", vm.TempoSourceText);
    }
}
