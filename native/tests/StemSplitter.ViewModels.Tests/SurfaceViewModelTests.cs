using StemSplitter.ViewModels.Mock;
using StemSplitter.ViewModels.State;

namespace StemSplitter.ViewModels.Tests;

/// <summary>The library drawer, live surfaces and the settings sheet against <see cref="MockSession"/>.</summary>
public class SurfaceViewModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 17, 0, 0, TimeSpan.Zero);

    private static (MockSession Mock, MainWindowViewModel Vm) Make(MockScenario? scenario = null)
    {
        var mock = new MockSession(scenario, () => Now);
        return (mock, new MainWindowViewModel(mock, mock, new ImmediateDispatcher(), mock.Scenario, () => Now));
    }

    // ---------------------------------------------------------------- library

    [Fact]
    public async Task Library_lists_recent_first_and_marks_captured_sessions()
    {
        var (_, vm) = Make();
        await vm.Library.Open();
        Assert.True(vm.Library.IsOpen);
        Assert.Equal(6, vm.Library.Items.Count);
        Assert.Equal("14 minutes ago", vm.Library.Items[0].Age);
        var capture = Assert.Single(vm.Library.Items, i => i.IsCapture);
        Assert.Contains("only copy", capture.DeletePrompt);
        Assert.Contains(vm.Library.Items, i => !i.IsComplete && i.Progress is > 0 and < 1);
    }

    [Fact]
    public async Task Clicking_a_track_loads_it_and_closes_the_drawer()
    {
        var (mock, vm) = Make();
        await vm.Library.Open();
        var item = vm.Library.Items[1];
        await item.LoadCommand.ExecuteAsync(null);
        Assert.False(vm.Library.IsOpen);
        Assert.Equal(item.Track.Id, mock.Current.Track?.Id);
        Assert.True(vm.Library.Items.Single(i => i.Track.Id == item.Track.Id).IsActive);
    }

    [Fact]
    public async Task Delete_asks_in_the_row_first()
    {
        var (mock, vm) = Make();
        await vm.Library.Open();
        var item = vm.Library.Items[2];
        item.AskDeleteCommand.Execute(null);
        Assert.True(item.IsConfirmingDelete);
        Assert.Equal(6, mock.Library.Count); // nothing deleted yet

        item.CancelDeleteCommand.Execute(null);
        Assert.False(item.IsConfirmingDelete);

        item.AskDeleteCommand.Execute(null);
        await item.ConfirmDeleteCommand.ExecuteAsync(null);
        Assert.Equal(5, mock.Library.Count);
        Assert.DoesNotContain(item, vm.Library.Items);
    }

    [Fact]
    public async Task Deleting_the_open_track_is_refused_with_a_reason()
    {
        var (_, vm) = Make();
        await vm.Library.Open();
        await vm.Library.Items[0].LoadCommand.ExecuteAsync(null);
        await vm.Library.Open();
        var open = vm.Library.Items.Single(i => i.IsActive);
        open.AskDeleteCommand.Execute(null);
        await open.ConfirmDeleteCommand.ExecuteAsync(null);
        Assert.Contains("open", vm.AlertText);
        Assert.Contains(open, vm.Library.Items);
    }

    [Fact]
    public async Task L_toggles_the_library()
    {
        var (_, vm) = Make();
        Assert.True(vm.HandleShortcut(Shortcut.Library));
        await Task.Yield();
        Assert.True(vm.Library.IsOpen);
        Assert.True(vm.IsOverlayOpen);
        vm.HandleShortcut(Shortcut.Library);
        Assert.False(vm.Library.IsOpen);
    }

    // ---------------------------------------------------------------- live

    [Fact]
    public async Task The_picker_lists_system_apps_and_inputs()
    {
        var (_, vm) = Make();
        await vm.Live.OpenPicker();
        Assert.True(vm.Live.IsPickerOpen);
        Assert.Equal("System", Assert.Single(vm.Live.SystemSources).Name);
        Assert.Contains(vm.Live.Apps, a => a.Name == "Safari");
        Assert.NotEmpty(vm.Live.Inputs);
        Assert.True(vm.Live.AppsReady);
        Assert.True(vm.Live.InputsReady);
    }

    [Fact]
    public async Task Open_apps_that_are_not_playing_are_listed_apart_and_say_they_wait()
    {
        var (_, vm) = Make();
        await vm.Live.OpenPicker();
        Assert.DoesNotContain(vm.Live.Apps, a => a.Name == "Firefox");
        var firefox = Assert.Single(vm.Live.IdleApps, a => a.Name == "Firefox");
        Assert.True(firefox.IsIdle);
        Assert.True(vm.Live.HasIdleApps);
        Assert.NotEqual(vm.Live.Apps.First().Hint, firefox.Hint);
    }

    [Fact]
    public async Task Permission_not_asked_yet_offers_the_prompt_then_the_sources()
    {
        var (_, vm) = Make(new MockScenario { SystemAudioPermission = "notDetermined" });
        await vm.Live.OpenPicker();
        Assert.True(vm.Live.SystemAudioNeedsAsking);
        Assert.False(vm.Live.AppsReady);

        await vm.Live.AllowSystemAudioCommand.ExecuteAsync(null);
        Assert.False(vm.Live.SystemAudioNeedsAsking);
        Assert.True(vm.Live.AppsReady);
    }

    [Fact]
    public async Task Denied_permission_says_where_to_change_it()
    {
        var (_, vm) = Make(new MockScenario { SystemAudioPermission = "denied" });
        await vm.Live.OpenPicker();
        Assert.True(vm.Live.SystemAudioDenied);
        // The Mac sentence names the settings pane; Windows has no such switch for app audio (PlatformWording).
        Assert.Contains(OperatingSystem.IsWindows() ? "Windows did not let Stem Splitter capture audio" : "System Settings", vm.Live.SystemAudioDeniedText);
        Assert.False(vm.Live.AppsReady);
    }

    [Fact]
    public async Task Unsupported_capture_prints_the_capability_reason()
    {
        const string reason = "Capturing another app's sound needs macOS 14.2 or later.";
        var (_, vm) = Make(new MockScenario { CaptureUnsupportedReason = reason });
        await vm.Live.OpenPicker();
        Assert.Equal(reason, vm.Live.AppsUnsupportedReason);
        Assert.False(vm.Live.AppsReady);
        Assert.True(vm.Live.InputsReady);
    }

    [Fact]
    public async Task The_cpu_tier_refuses_live_capture_in_one_sentence()
    {
        var (_, vm) = Make(new MockScenario { Tier = HardwareTier.Cpu });
        await vm.Live.OpenPicker();
        Assert.NotNull(vm.Live.TierRefusal);
        Assert.False(vm.Live.AppsReady);
        Assert.False(vm.Live.InputsReady);
    }

    [Fact]
    public async Task A_live_session_shows_source_delay_and_keep_stems()
    {
        var (mock, vm) = Make();
        await vm.Live.OpenPicker();
        await vm.Live.Apps.First(a => a.Name == "Safari").StartCommand.ExecuteAsync(null);

        Assert.False(vm.Live.IsPickerOpen);
        Assert.True(vm.IsLiveView);
        Assert.False(vm.IsFileDeck);
        Assert.Equal("Safari", vm.Live.SourceName);
        Assert.Equal("Stems play 8.6 s after Safari.", vm.Live.DelayText);
        Assert.Equal("Not keeping stems", vm.Live.KeepStemsText);
        Assert.Equal(4, vm.Strips.Count);

        // Filling the delay first, then on air.
        Assert.True(vm.Live.IsFilling);
        Assert.Equal(StatusKind.Buffering, vm.Status.Kind);
        mock.Advance(4.3);
        vm.OnFrame(4.3);
        Assert.InRange(vm.Live.FillProgress, 0.45, 0.55);
        mock.Advance(5);
        vm.OnFrame(0.016);
        Assert.False(vm.Live.IsFilling);
        Assert.Equal(StatusKind.Live, vm.Status.Kind);
        Assert.Equal("Live from Safari", vm.Status.Text);

        // The mixer works the same in live mode.
        vm.HandleShortcut(Shortcut.Mute, 4);
        Assert.True(mock.Current.Stems[3].Mute);

        await vm.Live.Stop();
        Assert.False(vm.IsLiveView);
    }

    [Fact]
    public async Task Keep_live_stems_is_a_setting_and_kept_sessions_reach_the_library()
    {
        var (mock, vm) = Make();
        await vm.Settings.Open();
        vm.Settings.KeepLiveStems = true;
        await vm.Settings.Close();

        await vm.Live.OpenPicker();
        await vm.Live.SystemSources[0].StartCommand.ExecuteAsync(null);
        Assert.Equal("Keeping stems", vm.Live.KeepStemsText);
        mock.Advance(30);
        await vm.Live.Stop();

        await vm.Library.Open();
        Assert.Equal("Live: System", vm.Library.Items[0].Title);
        Assert.True(vm.Library.Items[0].IsCapture);
    }

    [Fact]
    public async Task Stopping_live_returns_to_the_previous_file()
    {
        var (mock, vm) = Make();
        await vm.OpenPath("/music/Before.mp3");
        await vm.Live.OpenPicker();
        await vm.Live.Inputs[0].StartCommand.ExecuteAsync(null);
        Assert.True(vm.IsLiveView);
        await vm.Live.Stop();
        Assert.Equal("Before", mock.Current.Track?.Title);
        Assert.True(vm.IsFileDeck);
    }

    // ---------------------------------------------------------------- settings and first run

    [Fact]
    public async Task First_run_opens_the_sheet_with_the_tier_in_one_sentence()
    {
        var (mock, vm) = Make(new MockScenario { FirstRun = true });
        await vm.InitializeAsync();
        Assert.True(vm.Settings.IsOpen);
        Assert.True(vm.Settings.IsFirstRun);
        Assert.Equal("Start", vm.Settings.DoneText);
        Assert.True(vm.Settings.IsGpuTier);
        Assert.EndsWith(".", vm.Settings.TierSentence);
        Assert.Equal(1, vm.Settings.TierSentence.Count(c => c == '.'));
        Assert.True(vm.Settings.AllGood);

        await vm.Settings.Close();
        Assert.False(vm.Settings.IsOpen);

        // Not again on the next start.
        var again = new MainWindowViewModel(mock, mock, new ImmediateDispatcher(), mock.Scenario, () => Now);
        await again.InitializeAsync();
        Assert.False(again.Settings.IsOpen);
    }

    [Fact]
    public async Task Missing_tools_say_what_to_do()
    {
        var (_, vm) = Make(new MockScenario { FFmpegMissing = true, ModelMissing = true });
        await vm.Settings.Open();
        Assert.False(vm.Settings.Ffmpeg!.Ok);
        Assert.Equal("brew install ffmpeg", vm.Settings.Ffmpeg.FixCommand);
        Assert.True(vm.Settings.ModelMissing);
        Assert.False(vm.Settings.AllGood);

        await vm.Settings.ModelSetup.AcceptCommand.ExecuteAsync(null);
        Assert.False(vm.Settings.ModelMissing);
    }

    [Fact]
    public async Task Settings_offer_devices_and_no_delay_or_tier_setting()
    {
        var (_, vm) = Make();
        await vm.Settings.Open();
        Assert.Contains("Mac Studio Speakers", vm.Settings.OutputDevices);
        Assert.Equal("Mac Studio Speakers", vm.Settings.OutputDevice);
        Assert.NotEmpty(vm.Settings.InputDevices);

        var settable = typeof(SettingsViewModel).GetProperties()
            .Where(p => p.CanWrite && p.SetMethod!.IsPublic)
            .Select(p => p.Name.ToLowerInvariant())
            .ToList();
        Assert.DoesNotContain(settable, n => n.Contains("delay"));
        Assert.DoesNotContain("tier", settable); // measured, never chosen
    }

    [Fact]
    public async Task The_cpu_tier_sheet_uses_the_amber_lamp()
    {
        var (_, vm) = Make(new MockScenario { Tier = HardwareTier.Cpu });
        await vm.Settings.Open();
        Assert.True(vm.Settings.IsCpuTier);
        Assert.Contains("splits first", vm.Settings.TierSentence);
    }
}
