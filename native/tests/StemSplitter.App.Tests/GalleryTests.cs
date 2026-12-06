using Avalonia.Headless.XUnit;
using StemSplitter.ViewModels;
using StemSplitter.ViewModels.Mock;
using StemSplitter.ViewModels.State;

namespace StemSplitter.App.Tests;

/// <summary>
/// Every surface, rendered for a design review. Each state is reached through the mock like a user would reach it.
/// Images are written only when <c>STEM_GALLERY_DIR</c> is set; otherwise each state is still built, laid out and
/// rendered, which catches binding and layout failures on every surface in the fast lane.
/// </summary>
public class GalleryTests
{
    private static void Shot(UiHarness ui, string name)
    {
        if (Environment.GetEnvironmentVariable("STEM_GALLERY_DIR") is { Length: > 0 } dir) ui.Save(Path.Combine(dir, name + ".png"));
        else ui.Pump();
    }

    [AvaloniaFact]
    public async Task Empty_with_recent_tracks_and_a_file_held_over_it()
    {
        var ui = new UiHarness();
        await ui.Vm.InitializeAsync();
        ui.Pump();
        Assert.True(ui.Find<Avalonia.Controls.Control>("EmptyView").IsVisible);
        Shot(ui, "empty");
        ui.Vm.IsDragOver = true;
        ui.Advance(0.3);
        Shot(ui, "empty-drag-over");
    }

    [AvaloniaFact]
    public async Task First_launch_while_the_host_starts_shows_the_checking_sheet()
    {
        var ui = new UiHarness(scenario: new MockScenario { FirstRun = true });
        var starting = new TaskCompletionSource();
        var init = ui.Vm.InitializeAsync(starting.Task);
        ui.Vm.ReportStartup("Preparing the model for this Mac");
        ui.Pump();
        Assert.True(ui.Vm.IsStarting);
        Assert.True(ui.Vm.Settings.IsOpen);
        Assert.True(ui.Vm.Settings.IsChecking);
        Assert.Equal("Preparing the model for this Mac", ui.Find<Avalonia.Controls.TextBlock>("CheckingText").Text);
        Assert.Equal("Starting up", ui.Vm.Status.Text);
        Shot(ui, "first-launch-starting");
        starting.SetResult();
        await init;
        ui.Pump();
        Assert.False(ui.Vm.IsStarting);
        Assert.False(ui.Vm.Settings.IsChecking);
        Assert.NotEmpty(ui.Vm.Settings.TierSentence);
    }

    [AvaloniaFact]
    public async Task Drag_over_a_loaded_deck()
    {
        var ui = new UiHarness();
        await ui.Vm.OpenPath("/m/a.mp3");
        ui.Advance(2);
        ui.Vm.IsDragOver = true;
        ui.Advance(0.3);
        Shot(ui, "deck-drag-over");
    }

    [AvaloniaFact]
    public async Task Cpu_tier_split_first()
    {
        var ui = new UiHarness(scenario: new MockScenario { Tier = HardwareTier.Cpu });
        await ui.Vm.OpenPath("/m/Long Song.flac");
        ui.Advance(14);
        Assert.Equal(StatusKind.Splitting, ui.Vm.Status.Kind);
        Shot(ui, "cpu-splitting");
    }

    [AvaloniaFact]
    public async Task Buffering_after_a_seek_ahead()
    {
        var ui = new UiHarness(scenario: new MockScenario { SeparationSpeed = 0.6 });
        await ui.Vm.OpenPath("/m/Song.mp3");
        ui.Advance(25);
        await ui.Vm.TogglePlay();
        await ui.Vm.SeekTo(120);
        ui.Advance(0.2);
        Assert.Equal(StatusKind.Buffering, ui.Vm.Status.Kind);
        Shot(ui, "buffering");
    }

    [AvaloniaFact]
    public async Task Count_in_settings_and_the_count_over_the_waveform()
    {
        var ui = new UiHarness(scenario: new MockScenario { SeparationSpeed = 200 });
        await ui.Vm.OpenPath("/m/Song.mp3");
        ui.Advance(10);
        await ui.Vm.SetLoop(20, 30);
        await ui.Vm.SetCountInBeats(4);
        await ui.Vm.SetCountInBpmFromText("96");
        await ui.Vm.ToggleCountIn();
        ui.Pump();
        Assert.Contains("on", ui.Find<Avalonia.Controls.Button>("CountInButton").Classes);

        var flyout = (Avalonia.Controls.Flyout)ui.Find<Avalonia.Controls.Button>("CountInButton").Flyout!;
        flyout.ShowAt(ui.Find<Avalonia.Controls.Button>("CountInButton"));
        ui.Pump();
        Shot(ui, "count-in-settings");
        flyout.Hide();

        await ui.Vm.TogglePlay();
        ui.Advance(1.0, step: 0.05); // 96 bpm: a click every 0.625 s, so this is the second
        Assert.True(ui.Vm.IsCountingIn);
        Assert.True(ui.Find<Avalonia.Controls.Border>("CountInOverlay").IsVisible);
        Shot(ui, "count-in-counting");
    }

    private static T InFlyout<T>(Avalonia.Controls.Flyout flyout, string name) where T : Avalonia.Controls.Control =>
        Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants((Avalonia.Controls.Control)flyout.Content!).OfType<T>().First(c => c.Name == name);

    [AvaloniaFact]
    public async Task Beat_grid_a_snapped_loop_and_the_tempo_corrections()
    {
        var ui = new UiHarness(scenario: new MockScenario { SeparationSpeed = 200 });
        await ui.Vm.OpenPath("/m/Practice Track.mp3");
        ui.Advance(10);
        await ui.Vm.GridFetch;
        await ui.Vm.SeekTo(86);
        await ui.Vm.LoopBars(4);
        ui.Pump();
        var wave = ui.Find<Avalonia.Controls.Control>("Waveform") as StemSplitter.App.Controls.WaveformControl;
        Assert.NotEmpty(wave!.DrawnMarks);
        Assert.Equal("4 bars", ui.Find<Avalonia.Controls.TextBlock>("LoopText").Text);
        Shot(ui, "practice-grid-snapped-loop");

        var button = ui.Find<Avalonia.Controls.Button>("CountInButton");
        var flyout = (Avalonia.Controls.Flyout)button.Flyout!;
        flyout.ShowAt(button);
        ui.Pump();
        Assert.True(InFlyout<Avalonia.Controls.Button>(flyout, "HalfTempoButton").IsEffectivelyEnabled);
        Shot(ui, "practice-popover-detected");
        flyout.Hide();

        // Corrected: halved, 20 ms later, bar 1 moved.
        await ui.Vm.HalfTempo();
        await ui.Vm.NudgeLater();
        await ui.Vm.NudgeLater();
        await ui.Vm.BarStartsHere();
        await ui.Vm.GridFetch;
        flyout.ShowAt(button);
        ui.Pump();
        Assert.True(InFlyout<Avalonia.Controls.Button>(flyout, "UseDetectedButton").IsVisible);
        Assert.Equal("+20 ms", InFlyout<Avalonia.Controls.TextBlock>(flyout, "NudgeText").Text);
        Shot(ui, "practice-popover-corrected");
        flyout.Hide();
    }

    /// <summary>Plays the mock in small steps, a frame at a time, until the speed changes.</summary>
    private static void PlayUntilAStep(UiHarness ui)
    {
        var before = ui.Mock.Current.Speed;
        for (int i = 0; i < 2000 && ui.Mock.Current.Speed == before; i++)
        {
            ui.Mock.Advance(0.05);
            ui.Vm.OnFrame(0.05);
        }
        ui.Pump();
        Assert.NotEqual(before, ui.Mock.Current.Speed);
    }

    [AvaloniaFact]
    public async Task Speed_trainer_sheet_ready_running_and_with_no_loop()
    {
        var none = new UiHarness(scenario: new MockScenario { SeparationSpeed = 200 });
        await none.Vm.OpenPath("/m/Practice Track.mp3");
        none.Advance(10);
        await none.Vm.GridFetch;
        await none.Vm.SeekTo(86);
        await none.Vm.OpenSpeedTrainer();
        none.Pump();
        Assert.True(none.Find<Avalonia.Controls.Border>("TrainerNoLoop").IsVisible);
        Assert.True(none.Find<Avalonia.Controls.Button>("TrainerLoopFromHere").IsVisible);
        Assert.False(none.Find<Avalonia.Controls.Button>("TrainerStart").IsEffectivelyEnabled);
        Shot(none, "trainer-sheet-no-loop");

        var ui = new UiHarness(scenario: new MockScenario { SeparationSpeed = 200 });
        await ui.Vm.OpenPath("/m/Practice Track.mp3");
        ui.Advance(10);
        await ui.Vm.GridFetch;
        await ui.Vm.SeekTo(86);
        await ui.Vm.LoopBars(4);
        await ui.Vm.OpenSpeedTrainer();
        ui.Pump();
        Assert.True(ui.Find<StemSplitter.App.Views.SpeedTrainerSheet>("SpeedTrainerSheet").IsVisible);
        Assert.True(ui.Find<Avalonia.Controls.Border>("TrainerPreview").IsVisible);
        Assert.Equal("in 12 passes, about 2 minutes", ui.Find<Avalonia.Controls.TextBlock>("TrainerPreviewDetail").Text);
        Assert.True(ui.Find<Avalonia.Controls.Button>("TrainerStart").IsEffectivelyEnabled);
        Shot(ui, "trainer-sheet-ready");

        // Started: the sheet closes, the readout carries the mark; at a step it is washed for a moment.
        await ui.Vm.Trainer.StartTrainingCommand.ExecuteAsync(null);
        ui.Pump();
        Assert.False(ui.Vm.Trainer.IsOpen);
        var mark = ui.Find<StemSplitter.App.Controls.StrokeIcon>("TrainerMark");
        Assert.True(mark.IsEffectivelyVisible);
        Shot(ui, "trainer-readout-training");
        PlayUntilAStep(ui);
        Assert.Contains("stepping", ui.Find<Avalonia.Controls.Button>("SpeedReadout").Classes);
        Shot(ui, "trainer-readout-step");
        ui.Vm.OnFrame(0.7);
        ui.Pump();
        Assert.DoesNotContain("stepping", ui.Find<Avalonia.Controls.Button>("SpeedReadout").Classes);

        // Opened while it runs: values locked, passes heard lit, Close and Stop.
        await ui.Vm.OpenSpeedTrainer();
        ui.Pump();
        Assert.True(ui.Find<Avalonia.Controls.Button>("TrainerStop").IsVisible);
        Assert.False(ui.Find<Avalonia.Controls.Button>("TrainerStart").IsVisible);
        Assert.False(ui.Find<Avalonia.Controls.Button>("TrainerStartUp").IsEffectivelyEnabled);
        Assert.Equal("Pass 1 of 2 at 75 %, next 80 %", ui.Find<Avalonia.Controls.TextBlock>("TrainerFooterText").Text);
        Shot(ui, "trainer-sheet-running");
        ui.Vm.CloseOverlays();
    }

    [AvaloniaFact]
    public async Task Speed_readout_at_the_target_and_in_a_narrow_window()
    {
        var ui = new UiHarness(width: 1180, scenario: new MockScenario { SeparationSpeed = 200 });
        await ui.Vm.OpenPath("/m/Practice Track.mp3");
        ui.Advance(10);
        await ui.Vm.GridFetch;
        await ui.Vm.SeekTo(86);
        await ui.Vm.LoopBars(4);
        await ui.Vm.OpenSpeedTrainer();
        ui.Vm.Trainer.Start = 90;
        ui.Vm.Trainer.Every = 1;
        await ui.Vm.Trainer.StartTrainingCommand.ExecuteAsync(null);
        ui.Pump();
        Assert.True(ui.Find<StemSplitter.App.Controls.StrokeIcon>("TrainerMark").IsEffectivelyVisible);
        Shot(ui, "trainer-readout-narrow");
        PlayUntilAStep(ui);
        PlayUntilAStep(ui);
        ui.Vm.OnFrame(0.7);
        ui.Pump();
        Assert.True(ui.Vm.IsTrainerDone);
        Assert.Contains("done", ui.Find<StemSplitter.App.Controls.StrokeIcon>("TrainerMark").Classes);
        Shot(ui, "trainer-readout-done-narrow");
    }

    [AvaloniaFact]
    public async Task Patchy_grid_and_no_steady_beat()
    {
        var patchy = new UiHarness(scenario: new MockScenario { SeparationSpeed = 200, PatchyGrid = true });
        await patchy.Vm.OpenPath("/m/Practice Track.mp3");
        patchy.Advance(10);
        await patchy.Vm.GridFetch;
        patchy.Pump();
        var duration = patchy.Mock.Current.Duration;
        var marks = (patchy.Find<Avalonia.Controls.Control>("Waveform") as StemSplitter.App.Controls.WaveformControl)!.DrawnMarks;
        Assert.NotEmpty(marks);
        Assert.DoesNotContain(marks, m => m.Seconds > duration * 0.46 && m.Seconds < duration * 0.54);
        Shot(patchy, "practice-grid-patchy");

        var none = new UiHarness(scenario: new MockScenario { SeparationSpeed = 200, NoSteadyBeat = true });
        await none.Vm.OpenPath("/m/Practice Track.mp3");
        none.Advance(10);
        await none.Vm.GridFetch;
        var button = none.Find<Avalonia.Controls.Button>("CountInButton");
        var flyout = (Avalonia.Controls.Flyout)button.Flyout!;
        flyout.ShowAt(button);
        none.Pump();
        Assert.False(InFlyout<Avalonia.Controls.Button>(flyout, "HalfTempoButton").IsEffectivelyEnabled);
        Assert.False(InFlyout<Avalonia.Controls.Button>(flyout, "BarStartsHereButton").IsEffectivelyEnabled);
        Assert.True(InFlyout<Avalonia.Controls.Button>(flyout, "TapButton").IsEffectivelyEnabled);
        Shot(none, "practice-popover-no-tempo");
        flyout.Hide();
    }

    [AvaloniaFact]
    public async Task Error_from_a_non_audio_file()
    {
        var ui = new UiHarness();
        await ui.Vm.OpenPaths(["/Users/me/Documents/setlist.pdf"]);
        ui.Pump();
        Assert.True(ui.Vm.HasAlert);
        Shot(ui, "error");
    }

    [AvaloniaFact]
    public async Task Solo_steps_the_other_strips_back()
    {
        var ui = new UiHarness();
        await ui.Vm.OpenPath("/m/Song.mp3");
        ui.Advance(3);
        await ui.Vm.TogglePlay();
        ui.Advance(6, 0.1);
        ui.Vm.HandleShortcut(Shortcut.Solo, 2);
        ui.Vm.HandleShortcut(Shortcut.Mute, 1);
        ui.Advance(0.3, 0.1);
        ui.PushMeters();
        Shot(ui, "solo");

        ui.Vm.Master.SoloOthers = ui.Vm.Master.SoloOthersChoices.Single(c => c.Db == -18);
        ui.Advance(0.3, 0.1);
        ui.PushMeters();
        Assert.True(ui.Vm.Strips[2].IsSoft);
        Shot(ui, "solo-soft");
    }

    [AvaloniaFact]
    public async Task Source_picker_states()
    {
        var ui = new UiHarness(scenario: new MockScenario { SystemAudioPermission = "notDetermined", MicrophonePermission = "denied" });
        await ui.Vm.Live.OpenPicker();
        ui.Advance(0.6, 0.1);
        Shot(ui, "picker-permission");

        ui.Mock.Scenario.SystemAudioPermission = "granted";
        ui.Mock.Scenario.MicrophonePermission = "granted";
        await ui.Vm.Live.RefreshSources();
        ui.Advance(0.1);
        Shot(ui, "picker");

        ui.Mock.Scenario.CaptureUnsupportedReason = "Capturing another app's sound needs macOS 14.2 or later; this Mac runs an older version.";
        await ui.Vm.Live.RefreshSources();
        ui.Advance(0.1);
        Shot(ui, "picker-unsupported");

        ui.Mock.Scenario.Tier = HardwareTier.Cpu;
        await ui.Vm.Live.RefreshSources();
        ui.Advance(0.1);
        Shot(ui, "picker-cpu");
    }

    [AvaloniaFact]
    public async Task Live_while_the_delay_fills()
    {
        var ui = new UiHarness();
        await ui.Vm.Live.OpenPicker();
        await ui.Vm.Live.SystemSources[0].StartCommand.ExecuteAsync(null);
        for (var i = 0; i < 30; i++) { ui.Mock.Advance(0.1); ui.Vm.OnFrame(0.1); }
        ui.Advance(0.6, 0.1);
        Assert.True(ui.Vm.Live.IsFilling);
        Shot(ui, "live-filling");
    }

    [AvaloniaFact]
    public async Task Live_kept_session_rewound_with_a_capture_notice()
    {
        var ui = new UiHarness();
        await ui.Vm.Settings.Open();
        ui.Vm.Settings.KeepLiveStems = true;
        await ui.Vm.Settings.Close();
        await ui.Vm.Live.OpenPicker();
        await ui.Vm.Live.SystemSources[0].StartCommand.ExecuteAsync(null);
        ui.Advance(34, 0.25);
        Assert.True(ui.Vm.Live.CanRewind);
        Assert.True(ui.Find<Avalonia.Controls.Control>("RewindRow").IsVisible);
        Shot(ui, "live-kept");

        await ui.Vm.SeekTo(9);
        ui.Mock.RaiseLiveNotice("Only silence is arriving from the source. It may be paused, or the system may be refusing the capture.",
            StemSplitter.ViewModels.State.LiveNoticeKind.SilenceSuspected);
        ui.Advance(2.5, 0.25);
        Assert.False(ui.Vm.Live.AtLiveEdge);
        Assert.True(ui.Find<Avalonia.Controls.Control>("LiveNotice").IsVisible);
        Assert.True(ui.Find<Avalonia.Controls.Control>("BackToLiveButton").IsVisible);
        Shot(ui, "live-rewound-notice");

        // The smallest window the app allows: the rewind row and the mixer still fit.
        var small = new UiHarness(980, 660);
        await small.Vm.Settings.Open();
        small.Vm.Settings.KeepLiveStems = true;
        await small.Vm.Settings.Close();
        await small.Vm.Live.OpenPicker();
        await small.Vm.Live.SystemSources[0].StartCommand.ExecuteAsync(null);
        small.Advance(30, 0.25);
        Shot(small, "live-kept-small");
        small.Mock.RaiseLiveNotice("The audio device changed; the capture carries on.", StemSplitter.ViewModels.State.LiveNoticeKind.DeviceChanged);
        small.Advance(0.5, 0.25);
        Shot(small, "live-kept-small-notice");
    }

    [AvaloniaFact]
    public async Task The_simulated_source_row_shows_only_when_switched_on()
    {
        var ui = new UiHarness();
        await ui.Vm.Live.OpenPicker();
        ui.Advance(0.6, 0.1);
        Assert.False(ui.Find<Avalonia.Controls.Control>("SimulateSection").IsVisible);

        ui.Vm.Live.SimulateEnabled = true;
        ui.Advance(0.2, 0.1);
        Assert.True(ui.Find<Avalonia.Controls.Control>("SimulateSection").IsVisible);
        Shot(ui, "picker-simulate");
    }

    [AvaloniaFact]
    public async Task First_run_and_settings()
    {
        var ui = new UiHarness(scenario: new MockScenario { FirstRun = true, FFmpegMissing = true, ModelMissing = true });
        await ui.Vm.InitializeAsync();
        ui.Advance(0.3);
        Assert.True(ui.Vm.Settings.IsOpen);
        Shot(ui, "first-run-missing");

        ui.Mock.Scenario.FFmpegMissing = false;
        await ui.Vm.Settings.ModelSetup.AcceptCommand.ExecuteAsync(null);
        ui.Advance(0.1);
        Shot(ui, "first-run-ok");
        await ui.Vm.Settings.Close();

        ui.Mock.Scenario.Tier = HardwareTier.Cpu;
        await ui.Vm.Settings.Open();
        ui.Advance(0.1);
        Shot(ui, "settings-cpu");
    }

    [AvaloniaFact]
    public async Task Model_setup_from_consent_through_progress_to_settings()
    {
        // D8: every state reached through the mock's models.install, as the real command behaves.
        var ui = new UiHarness(scenario: new MockScenario { FirstRun = true, ModelMissing = true, ModelSetupHoldAt = 0.48 });
        await ui.Vm.InitializeAsync();
        ui.Advance(0.3);
        var setup = ui.Vm.Settings.ModelSetup;
        Assert.True(setup.IsAskingConsent);
        Assert.True(ui.Find<Avalonia.Controls.Control>("ModelConsent").IsVisible);
        Assert.Contains("scientific purposes", ui.Find<Avalonia.Controls.TextBlock>("AuthorStatement").Text);
        Shot(ui, "model-consent");

        var running = setup.AcceptCommand.ExecuteAsync(null);
        ui.Advance(0.3);
        Assert.True(ui.Find<Avalonia.Controls.Control>("ModelProgress").IsVisible);
        Shot(ui, "model-progress");

        setup.CancelCommand.Execute(null);
        await running;
        ui.Advance(0.1);
        Assert.True(ui.Find<Avalonia.Controls.Control>("ModelPaused").IsVisible);
        Shot(ui, "model-paused");

        ui.Mock.Scenario.ModelSetupHoldAt = null;
        ui.Mock.Scenario.ModelSetupFailure = "network";
        await setup.SetUpCommand.ExecuteAsync(null);
        ui.Advance(0.1);
        Assert.True(ui.Find<Avalonia.Controls.Control>("ModelFailed").IsVisible);
        Shot(ui, "model-failed-network");

        ui.Mock.Scenario.ModelSetupFailure = "hashMismatch";
        await setup.RetryCommand.ExecuteAsync(null);
        ui.Advance(0.1);
        Shot(ui, "model-failed-hash");

        await setup.RetryCommand.ExecuteAsync(null);
        ui.Advance(0.1);
        Assert.True(ui.Find<Avalonia.Controls.Control>("ModelReady").IsVisible);
        Shot(ui, "model-ready-first-run");
        await ui.Vm.Settings.Close();

        await ui.Vm.Settings.Open();
        ui.Advance(0.1);
        Assert.True(ui.Find<Avalonia.Controls.Control>("RebuildModel").IsVisible);
        Shot(ui, "model-settings");

        var declined = new UiHarness(scenario: new MockScenario { FirstRun = true, ModelMissing = true });
        await declined.Vm.InitializeAsync();
        declined.Vm.Settings.ModelSetup.DeclineCommand.Execute(null);
        declined.Advance(0.1);
        Assert.True(declined.Find<Avalonia.Controls.Control>("ModelDeclined").IsVisible);
        Shot(declined, "model-declined");
    }

    [AvaloniaFact]
    public async Task Recorded_file_offers_the_reveal_link()
    {
        var ui = new UiHarness();
        await ui.Vm.OpenPath("/m/Song.mp3");
        ui.Advance(3);
        await ui.Vm.TogglePlay();
        await ui.Vm.Recorder.Toggle();
        ui.Advance(4.2, 0.1);
        await ui.Vm.Recorder.Toggle();
        ui.Advance(0.1);
        Assert.True(ui.Find<Avalonia.Controls.Control>("Transport").IsVisible);
        Shot(ui, "recorded");
    }

    [AvaloniaTheory]
    [InlineData(1024, 680, "laptop-small")]
    [InlineData(1280, 800, "laptop")]
    [InlineData(1920, 1080, "display-1080")]
    [InlineData(2560, 1440, "display-1440")]
    public async Task Sizes(double w, double h, string name)
    {
        var ui = new UiHarness(w, h);
        await ui.Vm.OpenPath("/m/Some Song With A Fairly Long Title (Live at the Fillmore).mp3");
        ui.Advance(3);
        await ui.Vm.TogglePlay();
        ui.Advance(8, 0.1);
        ui.PushMeters();
        Shot(ui, "size-" + name);
    }
}
