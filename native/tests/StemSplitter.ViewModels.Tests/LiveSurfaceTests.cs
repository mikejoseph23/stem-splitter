using StemSplitter.ViewModels.Mock;
using StemSplitter.ViewModels.State;

namespace StemSplitter.ViewModels.Tests;

/// <summary>
/// The live status, the notices, the rewind bar and the test-only simulated source, against <see cref="MockSession"/>
/// (which reports the same live block as the real player: playing from the first second, the captured seconds moving
/// without a change event, the live edge a delay behind them).
/// </summary>
public class LiveSurfaceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 17, 0, 0, TimeSpan.Zero);

    private static (MockSession Mock, MainWindowViewModel Vm) Make(MockScenario? scenario = null)
    {
        var mock = new MockSession(scenario, () => Now);
        return (mock, new MainWindowViewModel(mock, mock, new ImmediateDispatcher(), mock.Scenario, () => Now));
    }

    /// <summary>Moves the mock and lets the view model see it, as the window's frame loop does.</summary>
    private static void Run(MockSession mock, MainWindowViewModel vm, double seconds)
    {
        for (var t = 0.0; t < seconds; t += 0.25)
        {
            mock.Advance(0.25);
            vm.OnFrame(0.25);
        }
    }

    private static async Task StartSystem(MainWindowViewModel vm)
    {
        await vm.Live.OpenPicker();
        await vm.Live.SystemSources[0].StartCommand.ExecuteAsync(null);
    }

    [Fact]
    public async Task The_fill_follows_the_seconds_the_player_says_it_captured()
    {
        var (mock, vm) = Make();
        await StartSystem(vm);
        Run(mock, vm, 3);
        Assert.True(vm.Live.IsFilling);
        Assert.Equal(3, vm.Live.SecondsCaptured, 1);
        Assert.Equal(3 / vm.Live.DelaySeconds, vm.Live.FillProgress, 2);
        Assert.Equal("Sound in 6 s", vm.Live.FillText); // 8.6 s delay, 3 s captured
        Assert.Equal(StatusKind.Buffering, vm.Status.Kind);
        Assert.Contains("Sound starts in 6 s", vm.Status.Sub);

        Run(mock, vm, 6);
        Assert.False(vm.Live.IsFilling);
        Assert.Equal(StatusKind.Live, vm.Status.Kind);
        Assert.Equal("0:09", vm.Live.ElapsedText);
    }

    [Fact]
    public async Task The_delay_is_said_in_plain_words()
    {
        var (mock, vm) = Make();
        await StartSystem(vm);
        Run(mock, vm, 10);
        Assert.Equal("8.6 seconds behind System", vm.Live.DelayText);
        Assert.Contains("happened 8.6 seconds ago", vm.Live.DelayExplain);
        Assert.Equal("8.6 seconds behind", vm.Status.Sub);
    }

    [Fact]
    public async Task A_capture_notice_shows_in_the_live_status_and_a_warning_turns_the_status_amber()
    {
        var (mock, vm) = Make();
        await StartSystem(vm);
        Run(mock, vm, 10);
        Assert.False(vm.Live.HasNotice);

        mock.RaiseLiveNotice("The audio device changed; the capture carries on.", LiveNoticeKind.DeviceChanged);
        Assert.True(vm.Live.HasNotice);
        Assert.False(vm.Live.NoticeIsWarning);
        Assert.Equal(StatusKind.Live, vm.Status.Kind);

        mock.RaiseLiveNotice("Only silence is arriving from the source. It may be paused, or the system may be refusing the capture.", LiveNoticeKind.SilenceSuspected);
        Assert.True(vm.Live.NoticeIsWarning);
        Assert.Equal(StatusKind.Buffering, vm.Status.Kind);
        Assert.StartsWith("Only silence", vm.Status.Sub);

        await vm.Live.Stop();
        Assert.False(vm.Live.HasNotice);
    }

    [Fact]
    public async Task A_session_that_is_not_kept_cannot_be_rewound_and_says_how_to_keep_it()
    {
        var (mock, vm) = Make();
        await StartSystem(vm);
        Run(mock, vm, 12);
        Assert.False(vm.Live.CanRewind);
        Assert.False(vm.CanPlay);

        await vm.SeekTo(2);
        Assert.Equal(Core.Player.StemPlayer.RewindNeedsKeptStems, vm.AlertText);
        Assert.True(mock.Current.Live!.AtLiveEdge);
    }

    [Fact]
    public async Task A_kept_session_rewinds_replays_and_returns_to_live()
    {
        var (mock, vm) = Make();
        await vm.Settings.Open();
        vm.Settings.KeepLiveStems = true;
        await vm.Settings.Close();
        await StartSystem(vm);
        Run(mock, vm, 20); // 11.4 s of separated audio behind a 20 s capture
        Assert.True(vm.Live.CanRewind);
        Assert.True(vm.CanPlay);
        Assert.True(vm.Live.AtLiveEdge);
        Assert.Equal("Live", vm.Live.BehindEdgeText);

        await vm.SeekTo(2);
        vm.OnFrame(0.016);
        Assert.False(vm.Live.AtLiveEdge);
        Assert.Equal(2, vm.Position, 1);
        Assert.Equal("Replaying System", vm.Status.Text);
        Assert.Equal("0:09 behind live", vm.Status.Sub);
        Assert.Contains("Back to live", vm.Live.DelayExplain);

        Run(mock, vm, 5);
        Assert.Equal(7, vm.Position, 1); // it plays on from where it was put
        Assert.False(vm.Live.AtLiveEdge);

        await vm.TogglePlay(); // pause the replay
        Run(mock, vm, 3);
        Assert.Equal(7, vm.Position, 1);
        await vm.TogglePlay();
        Assert.False(mock.Current.Status == PlayerStatus.Paused);

        await vm.SeekTo(vm.Duration); // the end of the bar follows the edge again
        Assert.True(mock.Current.Live!.AtLiveEdge);
        Assert.Equal("Live", vm.Live.BehindEdgeText);
    }

    [Fact]
    public async Task Stopping_a_kept_session_puts_it_in_the_library_drawer()
    {
        var (mock, vm) = Make();
        await vm.Settings.Open();
        vm.Settings.KeepLiveStems = true;
        await vm.Settings.Close();
        await vm.Library.Open();
        var before = vm.Library.Items.Count;
        vm.Library.Close();

        await StartSystem(vm);
        Run(mock, vm, 30);
        await vm.Live.Stop();

        Assert.Equal("Live: System", vm.Live.KeptTitle);
        Assert.Equal(before + 1, vm.Library.Items.Count); // refreshed by the stop itself, the drawer need not be open
        Assert.True(vm.Library.Items[0].IsCapture);
    }

    [Fact]
    public async Task A_session_that_is_not_kept_leaves_the_library_alone()
    {
        var (mock, vm) = Make();
        await vm.Library.Open();
        var before = vm.Library.Items.Count;
        await StartSystem(vm);
        Run(mock, vm, 12);
        await vm.Live.Stop();
        Assert.Null(vm.Live.KeptTitle);
        Assert.Equal(before, vm.Library.Items.Count);
    }

    [Fact]
    public async Task The_simulated_source_is_hidden_unless_switched_on_and_starts_a_session_from_a_file()
    {
        var (mock, vm) = Make();
        Assert.False(vm.Live.SimulateEnabled); // a normal build never shows it

        vm.Live.SimulateEnabled = true;
        vm.PickFile = () => Task.FromResult<string?>("/music/Test Tone.wav");
        await vm.Live.StartSimulatedCommand.ExecuteAsync(null);
        Assert.True(vm.IsLiveView);
        Assert.Equal("Test Tone", vm.Live.SourceName);

        vm.PickFile = () => Task.FromResult<string?>(null); // a cancelled picker starts nothing more
        await vm.Live.Stop();
        await vm.Live.StartSimulatedCommand.ExecuteAsync(null);
        Assert.False(vm.IsLiveView);
        Assert.Single(mock.Log, n => n == "capture.start");
    }

    [Fact]
    public async Task A_refused_start_keeps_the_picker_open_and_shows_the_reason()
    {
        var (_, vm) = Make(new MockScenario { MicrophonePermission = "denied" });
        await vm.Live.OpenPicker();
        Assert.True(vm.Live.MicrophoneDenied);
        await vm.Live.Inputs[0].StartCommand.ExecuteAsync(null); // the row is hidden, but a stale one can still be pressed
        Assert.True(vm.Live.IsPickerOpen);
        Assert.Contains("Microphone", vm.AlertText);
    }
}
