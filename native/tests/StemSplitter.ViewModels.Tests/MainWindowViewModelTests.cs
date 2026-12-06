using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.ViewModels.Mock;
using StemSplitter.ViewModels.State;

namespace StemSplitter.ViewModels.Tests;

/// <summary>
/// The main window's view model against <see cref="MockSession"/>. Each test builds its own session: a session is a
/// few objects in memory with no files, threads or devices, and every test changes its state.
/// </summary>
public class MainWindowViewModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 17, 0, 0, TimeSpan.Zero);

    private static (MockSession Mock, MainWindowViewModel Vm) Make(MockScenario? scenario = null)
    {
        var mock = new MockSession(scenario, () => Now);
        var vm = new MainWindowViewModel(mock, mock, new ImmediateDispatcher(), mock.Scenario, () => Now, gainInterval: TimeSpan.Zero);
        return (mock, vm);
    }

    private static async Task<(MockSession, MainWindowViewModel)> Loaded(MockScenario? scenario = null)
    {
        var (mock, vm) = Make(scenario);
        await vm.OpenPath("/music/Some Song.mp3");
        mock.Advance(1.5);
        return (mock, vm);
    }

    [Fact]
    public void Starts_empty_and_inviting_a_drop()
    {
        var (_, vm) = Make();
        Assert.True(vm.IsEmptyView);
        Assert.False(vm.IsDeckView);
        Assert.Empty(vm.Strips);
        Assert.Equal(StatusKind.Idle, vm.Status.Kind);
        Assert.Equal("Drop a file anywhere", vm.Status.Sub);
        Assert.Equal("Stem Splitter", vm.WindowTitle);
    }

    [Fact]
    public async Task Opening_a_file_builds_one_strip_per_source_and_stays_paused()
    {
        var (mock, vm) = await Loaded();

        Assert.True(vm.IsDeckView);
        Assert.Equal(mock.Current.Track!.Sources, vm.Strips.Select(s => s.Name));
        Assert.Equal(new[] { "1", "2", "3", "4" }, vm.Strips.Select(s => s.KeyHint));
        Assert.Equal("Some Song", vm.Title);
        Assert.Equal(PlayerStatus.Ready, mock.Current.Status);
        Assert.False(vm.IsRolling);
        Assert.NotNull(vm.Peaks);
        Assert.Equal(StatusKind.Separating, vm.Status.Kind);
    }

    [Fact]
    public void Strips_follow_whatever_sources_the_state_has()
    {
        var feed = new StubFeed();
        var vm = new MainWindowViewModel(new StubBus(), feed, new ImmediateDispatcher());
        string[] six = ["drums", "bass", "other", "vocals", "guitar", "piano"];
        feed.Push(new PlayerSnapshot
        {
            Status = PlayerStatus.Ready,
            Duration = 30,
            Track = new TrackInfo { Id = "t", Title = "Six", Sources = six, Duration = 30, NumChunks = 3, ChunksReady = [true, true, true], Complete = true },
            Stems = six.Select(n => new StemSnapshot(n, 0, false, false)).ToList(),
        });
        Assert.Equal(six, vm.Strips.Select(s => s.Name));

        string[] two = ["vocals", "accompaniment"];
        feed.Push(feed.Current with
        {
            Track = feed.Current.Track! with { Sources = two },
            Stems = two.Select(n => new StemSnapshot(n, 0, false, false)).ToList(),
        });
        Assert.Equal(two, vm.Strips.Select(s => s.Name));
    }

    [Fact]
    public async Task Play_moves_the_position_and_pause_stops_it()
    {
        var (mock, vm) = await Loaded();
        await vm.TogglePlay();
        Assert.True(vm.IsRolling);
        mock.Advance(2);
        vm.OnFrame(0.016);
        Assert.InRange(vm.Position, 1.9, 2.1);
        Assert.Equal("0:02", vm.PositionText);

        await vm.TogglePlay();
        Assert.False(vm.IsRolling);
        var at = vm.Position;
        mock.Advance(2);
        vm.OnFrame(0.016);
        Assert.Equal(at, vm.Position);
    }

    [Fact]
    public async Task Number_keys_mute_shift_solos_and_zero_clears()
    {
        var (mock, vm) = await Loaded();

        Assert.True(vm.HandleShortcut(Shortcut.Mute, 2));
        Assert.True(mock.Current.Stems.Single(s => s.Name == "bass").Mute);
        Assert.True(vm.Strips[1].IsMuted);
        Assert.Equal("Muted", vm.Strips[1].Tag);

        Assert.True(vm.HandleShortcut(Shortcut.Solo, 4));
        Assert.True(vm.Strips[3].IsSoloed);
        Assert.True(vm.Strips[0].IsImplied);
        Assert.False(vm.Strips[1].IsImplied); // muted wins: it says muted, not implied
        Assert.True(vm.Master.CanClear);

        Assert.True(vm.HandleShortcut(Shortcut.ClearMutesAndSolos));
        Assert.All(mock.Current.Stems, s => Assert.False(s.Mute || s.Solo));
        Assert.False(vm.Master.CanClear);

        Assert.False(vm.HandleShortcut(Shortcut.Mute, 9)); // no ninth strip
    }

    [Fact]
    public async Task Soft_solo_keeps_the_others_as_a_reference_and_reset_all_puts_the_mix_back()
    {
        var (mock, vm) = await Loaded();
        Assert.Equal(-60, vm.Master.SoloOthers.Db); // off until picked
        Assert.False(vm.Master.CanReset);

        vm.Master.SoloOthers = vm.Master.SoloOthersChoices.Single(c => c.Db == -18);
        await WaitFor(() => mock.Current.SoloOthersDb == -18);
        Assert.True(vm.HandleShortcut(Shortcut.Solo, 2));
        Assert.True(vm.Strips[0].IsImplied);
        Assert.True(vm.Strips[0].IsSoft);
        Assert.Equal("−18 dB ref", vm.Strips[0].Tag);
        Assert.False(vm.Strips[1].IsSoft); // the soloed strip itself

        vm.Strips[2].GainDb = -6;
        await vm.Strips[2].GainSent;
        vm.Apply(mock.Current);
        Assert.True(vm.Master.CanReset);
        Assert.True(vm.Master.ResetAllCommand.CanExecute(null));

        await vm.Master.ResetAllCommand.ExecuteAsync(null);
        Assert.All(mock.Current.Stems, s => Assert.False(s.Mute || s.Solo || s.GainDb != 0));
        Assert.Equal(-18, mock.Current.SoloOthersDb); // the level is a preference and stays
        Assert.Equal(-18, vm.Master.SoloOthers.Db);
        Assert.False(vm.Master.CanReset);
        Assert.Equal(string.Empty, vm.Strips[0].Tag);

        vm.Master.SoloOthers = vm.Master.SoloOthersChoices[0];
        await WaitFor(() => mock.Current.SoloOthersDb == -60);
        Assert.True(vm.HandleShortcut(Shortcut.Solo, 2));
        Assert.Equal("Off (solo)", vm.Strips[0].Tag);
    }

    private static async Task WaitFor(Func<bool> done)
    {
        for (int i = 0; i < 200 && !done(); i++) await Task.Delay(5);
        Assert.True(done());
    }

    [Fact]
    public async Task Space_plays_and_arrows_seek()
    {
        var (mock, vm) = await Loaded();
        Assert.True(vm.HandleShortcut(Shortcut.PlayPause));
        Assert.Equal(PlayerStatus.Playing, mock.Current.Status);

        Assert.True(vm.HandleShortcut(Shortcut.SeekForward));
        Assert.Equal(5, mock.Current.Position, 3);
        Assert.True(vm.HandleShortcut(Shortcut.SeekBack));
        Assert.Equal(0, mock.Current.Position, 3);
    }

    [Fact]
    public void Space_is_always_taken_so_a_focused_button_never_gets_it()
    {
        var (_, vm) = Make();
        Assert.True(vm.HandleShortcut(Shortcut.PlayPause));
    }

    [Fact]
    public async Task Fader_moves_send_the_gain_and_reset_returns_to_zero()
    {
        var (mock, vm) = await Loaded();
        vm.Strips[0].GainDb = -12.34;
        Assert.Equal(-12.3, mock.Current.Stems[0].GainDb, 6);
        Assert.Equal("−12.3", vm.Strips[0].GainText);

        vm.Strips[0].ResetGain();
        Assert.Equal(0, mock.Current.Stems[0].GainDb);

        vm.Master.GainDb = 3;
        Assert.Equal(3, mock.Current.MasterDb);
    }

    [Fact]
    public async Task Seeking_into_an_unseparated_region_buffers_then_resumes()
    {
        var (mock, vm) = await Loaded(new MockScenario { SeparationSpeed = 0.6 });
        mock.Advance(20); // a few chunks
        await vm.TogglePlay();
        await vm.SeekTo(100);
        Assert.Equal(PlayerStatus.Buffering, mock.Current.Status);
        Assert.True(vm.IsWaiting);
        Assert.Equal(StatusKind.Buffering, vm.Status.Kind);
        Assert.StartsWith("Separating from 1:40", vm.Status.Sub);

        for (var i = 0; i < 400 && mock.Current.Status == PlayerStatus.Buffering; i++) mock.Advance(0.1);
        Assert.Equal(PlayerStatus.Playing, mock.Current.Status);
        Assert.False(vm.IsWaiting);
    }

    [Fact]
    public async Task Cpu_tier_splits_first_and_says_why_play_waits()
    {
        var (mock, vm) = await Loaded(new MockScenario { Tier = HardwareTier.Cpu });
        Assert.Equal(PlayerStatus.Splitting, mock.Current.Status);
        Assert.Equal(StatusKind.Splitting, vm.Status.Kind);
        Assert.True(vm.Status.ShowProgress);
        Assert.NotNull(vm.PlayBlockedReason);

        await vm.TogglePlay();
        Assert.Equal(vm.PlayBlockedReason, vm.AlertText);
        Assert.NotEqual(PlayerStatus.Playing, mock.Current.Status);

        var before = vm.Status.Progress;
        mock.Advance(10);
        Assert.True(vm.Status.Progress > before);

        mock.Advance(400);
        Assert.Equal(PlayerStatus.Ready, mock.Current.Status);
        Assert.Null(vm.PlayBlockedReason);
        Assert.Equal(StatusKind.Done, vm.Status.Kind);
    }

    [Fact]
    public async Task An_unreadable_file_shows_a_readable_error_and_offers_another()
    {
        var (mock, vm) = Make();
        await vm.OpenPaths(["/docs/notes.txt"]);
        Assert.Equal(PlayerStatus.Error, mock.Current.Status);
        Assert.Contains("not an audio file", vm.AlertText);
        Assert.True(vm.AlertOffersFile);
        Assert.Equal(StatusKind.Error, vm.Status.Kind);

        // And the app is still usable.
        await vm.OpenPath("/music/Fine.wav");
        Assert.Null(vm.AlertText);
        Assert.True(vm.IsDeckView);
    }

    [Fact]
    public async Task A_drop_prefers_the_audio_file_among_several()
    {
        var (mock, vm) = Make();
        await vm.OpenPaths(["/a/cover.jpg", "/a/Track 01.flac"]);
        Assert.Equal("Track 01", mock.Current.Track?.Title);
    }

    [Fact]
    public async Task A_format_that_needs_ffmpeg_with_none_installed_opens_the_guide_not_an_alert()
    {
        var (_, vm) = Make(new MockScenario { FFmpegMissing = true });
        await vm.OpenPath("/music/a.ogg");

        Assert.True(vm.Guide.IsOpen);
        Assert.True(vm.IsOverlayOpen);
        Assert.Contains("OGG", vm.Guide.Body);
        Assert.Equal("brew install ffmpeg", vm.Guide.InstallCommand);
        Assert.False(vm.HasAlert);
        Assert.True(vm.IsEmptyView);
    }

    [Fact]
    public async Task A_format_the_built_in_decoder_reads_opens_with_no_ffmpeg_and_no_guide()
    {
        var (_, vm) = Make(new MockScenario { FFmpegMissing = true });
        await vm.OpenPath("/music/a.mp3");

        Assert.False(vm.Guide.IsOpen);
        Assert.False(vm.HasAlert);
        Assert.False(vm.IsEmptyView);
    }

    [Fact]
    public async Task Check_again_opens_the_song_once_ffmpeg_is_found_and_says_so_while_it_is_not()
    {
        var scenario = new MockScenario { FFmpegMissing = true };
        var (_, vm) = Make(scenario);
        await vm.OpenPath("/music/a.ogg");

        await vm.Guide.CheckAgainCommand.ExecuteAsync(null);
        Assert.True(vm.Guide.IsOpen);
        Assert.True(vm.Guide.HasNote); // still not there

        scenario.FFmpegMissing = false; // installed meanwhile; no restart
        await vm.Guide.CheckAgainCommand.ExecuteAsync(null);
        Assert.False(vm.Guide.IsOpen);
        Assert.False(vm.IsEmptyView); // the song opened
    }

    [Fact]
    public async Task Escape_closes_the_guide_first()
    {
        var (_, vm) = Make(new MockScenario { FFmpegMissing = true });
        await vm.OpenPath("/music/a.ogg");
        Assert.True(vm.HandleShortcut(Shortcut.Close));
        Assert.False(vm.Guide.IsOpen);
    }

    [Fact]
    public async Task The_decoder_choice_is_saved_and_the_ffmpeg_row_is_optional_unless_ffmpeg_is_the_choice()
    {
        var (_, vm) = Make(new MockScenario { FFmpegMissing = true });
        await vm.Settings.Open();
        Assert.True(vm.Settings.Ffmpeg!.Optional);
        Assert.True(vm.Settings.AllGood); // a missing optional ffmpeg is not a problem
        Assert.Equal("auto", vm.Settings.SelectedDecoder!.Code);

        vm.Settings.SelectedDecoder = vm.Settings.Decoders.Single(d => d.Code == "ffmpeg");
        await vm.Settings.Check();
        Assert.False(vm.Settings.Ffmpeg!.Optional);
        Assert.Equal("ffmpeg", vm.Settings.SelectedDecoder!.Code);
        Assert.False(vm.Settings.AllGood);
    }

    [Fact]
    public async Task Escape_closes_the_top_overlay_first()
    {
        var (_, vm) = await Loaded();
        await vm.Library.Open();
        vm.Library.Items[1].AskDeleteCommand.Execute(null);
        Assert.True(vm.HandleShortcut(Shortcut.Close));
        Assert.True(vm.Library.IsOpen);          // first Esc cancels the confirmation
        Assert.False(vm.Library.Items[1].IsConfirmingDelete);
        Assert.True(vm.HandleShortcut(Shortcut.Close));
        Assert.False(vm.Library.IsOpen);
        Assert.False(vm.HandleShortcut(Shortcut.Close)); // nothing left: not handled
    }

    [Fact]
    public async Task Keys_do_not_reach_the_mixer_under_the_settings_sheet()
    {
        var (mock, vm) = await Loaded();
        await vm.Settings.Open();
        Assert.False(vm.HandleShortcut(Shortcut.Mute, 1));
        Assert.False(mock.Current.Stems[0].Mute);
    }

    [Fact]
    public async Task Recording_counts_up_and_offers_the_file_when_stopped()
    {
        var (mock, vm) = await Loaded();
        await vm.Recorder.Toggle();
        Assert.True(vm.Recorder.IsRecording);
        mock.Advance(7.4);
        vm.OnFrame(0.016);
        Assert.Equal("0:07.4", vm.Recorder.ElapsedText);
        Assert.False(vm.Recorder.HasLastFile);

        await vm.Recorder.Toggle();
        Assert.False(vm.Recorder.IsRecording);
        Assert.True(vm.Recorder.HasLastFile);
        Assert.EndsWith("Some Song.wav", vm.Recorder.LastFile);
        Assert.StartsWith("2026-", vm.Recorder.LastFileName);

        vm.Recorder.RevealCommand.Execute(null);
        Assert.Equal(Commands.UiCommandNames.ShellReveal, mock.Log[^1]);
    }

    [Fact]
    public async Task Monitoring_turns_on_and_reports_a_missing_permission()
    {
        var (mock, vm) = Make();
        await vm.InitializeAsync();
        Assert.Contains("USB Audio Interface", vm.Input.Devices);
        await vm.Input.ToggleMonitor();
        Assert.True(mock.Current.Monitor.On);
        Assert.True(vm.Input.IsMonitoring);
        vm.Input.GainDb = -6;
        Assert.Equal(-6, mock.Current.Monitor.GainDb);

        await vm.Input.ToggleMonitor();
        mock.Scenario.MicrophonePermission = "denied";
        await vm.Input.ToggleMonitor();
        Assert.False(mock.Current.Monitor.On);
        Assert.Contains("Microphone", vm.AlertText);
    }

    [Fact]
    public async Task Levels_reach_the_meters_on_each_frame()
    {
        var (mock, vm) = await Loaded();
        await vm.TogglePlay();
        mock.Advance(0.5);
        vm.OnFrame(0.016);
        Assert.All(vm.Strips, s => Assert.True(s.Level > 0));
        Assert.True(vm.Master.Level > 0);

        vm.HandleShortcut(Shortcut.Mute, 2);
        vm.OnFrame(0.016);
        Assert.Equal(0, vm.Strips[1].Level);
    }

    [Fact]
    public async Task Loop_keys_set_the_loop_at_the_playhead_toggle_and_clear_it_and_playback_wraps()
    {
        var (mock, vm) = await Loaded(new MockScenario { SeparationSpeed = 200 });
        Assert.False(vm.HasLoop);
        Assert.Equal("Loop", vm.LoopText);
        Assert.False(vm.ToggleLoopCommand.CanExecute(null));

        // The mock's grid is 120 bpm from 0.5 s: I and O land a few milliseconds before the nearest beat (the snap setting is beats).
        await vm.SeekTo(10.1);
        Assert.True(vm.HandleShortcut(Shortcut.LoopStart));
        await vm.SeekTo(14.1);
        Assert.True(vm.HandleShortcut(Shortcut.LoopEnd));
        var loop = mock.Current.Loop!;
        Assert.Equal(10 - StemSplitter.Core.Tempo.BeatSnap.LeadSeconds, loop.Start, 3);
        Assert.Equal(14 - StemSplitter.Core.Tempo.BeatSnap.LeadSeconds, loop.End, 3);
        Assert.Equal(LoopSnap.Beat, loop.Snap);
        Assert.Equal(2, loop.Bars);
        Assert.True(vm.IsLoopOn);
        Assert.Equal("2 bars", vm.LoopText);
        Assert.Equal("Loop 0:09.9 to 0:13.9, 2 bars.", vm.LoopTimesText);
        Assert.True(vm.ToggleLoopCommand.CanExecute(null));

        await vm.SeekTo(12);
        await vm.TogglePlay();
        mock.Advance(2.5);
        Assert.Equal(10.5, mock.Current.Position, 3); // wrapped at 14

        vm.HandleShortcut(Shortcut.LoopToggle);
        Assert.False(mock.Current.Loop!.On);
        Assert.True(vm.HasLoop);
        vm.HandleShortcut(Shortcut.LoopClear);
        Assert.Null(mock.Current.Loop);
        Assert.False(vm.HasLoop);

        await vm.SetLoop(20.1, 25.3); // the waveform's Shift-drag: on beats, but not whole bars
        Assert.Equal(LoopSnap.Beat, vm.Loop!.Snap);
        Assert.Null(vm.Loop.Bars);
        Assert.Equal("0:19 to 0:25", vm.LoopText);

        // With the bypass key, I sets the start exactly at the playhead.
        await vm.SeekTo(20.2);
        Assert.True(vm.HandleShortcut(Shortcut.LoopStart, free: true));
        Assert.Equal(20.2, vm.Loop!.Start, 3);
        Assert.Equal(LoopSnap.Off, vm.Loop.Snap);
        Assert.Equal("0:20 to 0:25", vm.LoopText);
    }

    [Fact]
    public async Task The_count_in_is_set_from_the_keys_and_the_flyout_and_the_big_number_shows_while_it_counts()
    {
        var (mock, vm) = await Loaded(new MockScenario { SeparationSpeed = 200 });
        Assert.True(vm.HasCountIn);
        Assert.False(vm.IsCountInOn);
        Assert.Equal(4, vm.CountInBeats);
        Assert.Equal("120", vm.CountInBpmText);

        Assert.True(vm.HandleShortcut(Shortcut.CountInToggle));
        Assert.True(vm.IsCountInOn);
        await vm.SetCountInBeats(2);
        Assert.True(vm.IsCountInBeats2);
        await vm.SetCountInBpmFromText("90");
        Assert.Equal("90", vm.CountInBpmText);
        await vm.SetCountInBpmFromText("fast"); // not a number: the old tempo stays
        Assert.Equal("90", vm.CountInBpmText);
        await vm.SetCountInBpmFromText("400");  // out of range: refused, the old tempo stays
        Assert.Equal("90", vm.CountInBpmText);
        Assert.False(string.IsNullOrEmpty(vm.AlertText));

        await vm.TogglePlay();
        mock.Advance(0.1);
        vm.OnFrame(0.016);
        Assert.True(vm.IsCountingIn);
        Assert.Equal("1", vm.CountInBeatText);
        Assert.Equal(0, mock.Current.Position, 3);
        mock.Advance(0.7); // 2 clicks at 90 bpm last 1.33 s: the second click sounds from 0.67 s
        vm.OnFrame(0.016);
        Assert.Equal("2", vm.CountInBeatText);
        mock.Advance(0.7);
        vm.OnFrame(0.016);
        Assert.False(vm.IsCountingIn);
        mock.Advance(1);
        Assert.True(mock.Current.Position > 0.5);
    }

    [Fact]
    public async Task Tapping_sets_the_tempo_from_the_second_tap()
    {
        var (mock, vm) = await Loaded(new MockScenario { SeparationSpeed = 200 });
        Assert.True(vm.HandleShortcut(Shortcut.TapTempo));
        Assert.Equal("120", vm.CountInBpmText); // one tap: no tempo yet
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.True(vm.HandleShortcut(Shortcut.TapTempo));
        Assert.InRange(mock.Current.CountIn!.Bpm, 100, 140);
    }

    [Fact]
    public async Task Loop_keys_do_nothing_without_a_track()
    {
        var (mock, vm) = Make();
        Assert.False(vm.HandleShortcut(Shortcut.LoopStart));
        Assert.False(vm.HandleShortcut(Shortcut.LoopToggle));
        Assert.DoesNotContain(Commands.UiCommandNames.LoopSet, mock.Log);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task The_offline_session_says_plainly_that_no_player_is_connected()
    {
        var offline = new OfflineSession();
        var vm = new MainWindowViewModel(offline, offline, new ImmediateDispatcher());
        await vm.InitializeAsync();
        Assert.Equal(OfflineSession.Message, vm.AlertText);
    }

    // ---------------------------------------------------------------- stubs

    private sealed class StubFeed : IPlayerStateFeed
    {
        public PlayerSnapshot Current { get; private set; } = PlayerSnapshot.Empty;
        public event Action<PlayerSnapshot>? Changed;
        public void Push(PlayerSnapshot s) { Current = s; Changed?.Invoke(s); }
        public void ReadLevels(Span<float> stemPeaks, out float monitorPeak, out float masterPeak) { stemPeaks.Clear(); monitorPeak = 0; masterPeak = 0; }
    }

    private sealed class StubBus : ICommandBus
    {
        public IReadOnlyList<CommandSpec> Catalog { get; } = [];
        public Task<JsonElement> ExecuteAsync(string name, JsonElement args, IProgress<CommandProgress>? progress, CancellationToken ct) =>
            Task.FromResult(JsonSerializer.SerializeToElement(new { }));
    }
}
