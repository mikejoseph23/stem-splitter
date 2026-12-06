#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.App.State;
using StemSplitter.Core.Live;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Settings;
using StemSplitter.Hosting;
using StemSplitter.ViewModels;
using Ui = StemSplitter.ViewModels.State;

namespace StemSplitter.App.Tests;

/// <summary>
/// The window's view model against the real command bus on a test host (<see cref="HostOptions.ForTests"/> with
/// <c>FakeCaptureSources</c>): the same wiring the window has (<see cref="CorePlayerFeed"/> over the core player,
/// <see cref="GatedCommandBus"/> over the host's bus), with a scriptable capture provider and a manual clock instead of
/// a sound card. The source picker, the live status, the notices, the input strip, the record button, the keep-stems
/// setting and the library drawer all run through the real commands here.
/// </summary>
public sealed class LiveWiringTests : IAsyncLifetime
{
    private readonly string _temp = Directory.CreateTempSubdirectory("stem-m21").FullName;
    private AppHost _app = null!;
    private CorePlayerFeed _feed = null!;
    private MainWindowViewModel _vm = null!;
    private readonly PumpedDispatcher _ui = new();

    private FakeCaptureProvider Provider => _app.Host.Get<FakeCaptureProvider>();
    private ManualClock Clock => _app.Host.Get<ManualClock>();

    public async ValueTask InitializeAsync()
    {
        _app = AppHost.Create(HostOptions.ForTests(_temp) with { FakeCaptureSources = true });
        await _app.StartAsync();
        _feed = new CorePlayerFeed();
        _feed.Attach(_app.Player);
        var bus = new GatedCommandBus(() => _app.Commands, Task.CompletedTask, () => null);
        _vm = new MainWindowViewModel(bus, _feed, _ui);
        await _vm.InitializeAsync();
        await _vm.Settings.Close(); // the first-run sheet on a fresh data root
    }

    public async ValueTask DisposeAsync()
    {
        _vm.Dispose();
        await _app.DisposeAsync();
        try { Directory.Delete(_temp, recursive: true); } catch (IOException) { }
    }

    /// <summary>Moves the manual clock, waits for the capture pump to have read what arrived, and gives the window a frame.</summary>
    private async Task Capture(double seconds)
    {
        double before = _feed.Current.Live!.SecondsCaptured;
        Clock.Advance(TimeSpan.FromSeconds(seconds));
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (_feed.Current.Live!.SecondsCaptured < before + seconds - 0.05)
        {
            _ui.Pump();
            Assert.True(DateTime.UtcNow < deadline, "the capture pump never read the audio that arrived");
            await Task.Delay(10);
        }
        Frame();
    }

    /// <summary>What the window does once per frame: runs what the player posted, then updates.</summary>
    private void Frame()
    {
        _ui.Pump();
        _vm.OnFrame(0.016);
    }

    private async Task Start(string name)
    {
        await _vm.Live.OpenPicker();
        var row = _vm.Live.Apps.Concat(_vm.Live.SystemSources).Concat(_vm.Live.Inputs).First(s => s.Name == name);
        await row.StartCommand.ExecuteAsync(null);
        Frame();
    }

    private async Task Stop()
    {
        await _vm.Live.Stop();
        Frame();
    }

    private async Task KeepStems()
    {
        await _vm.Settings.Open();
        _vm.Settings.KeepLiveStems = true;
        var settings = _app.Host.Get<SettingsStore>();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!settings.KeepLiveStems)
        {
            _ui.Pump();
            Assert.True(DateTime.UtcNow < deadline, "the keep-live-stems switch never reached the settings");
            await Task.Delay(10);
        }
        await _vm.Settings.Close();
    }

    // ---------------------------------------------------------------- the picker

    [Fact]
    public async Task The_picker_lists_what_the_provider_lists_and_the_permission_states_it_reports()
    {
        Provider.SystemAudioPermission = PermissionState.NotDetermined;
        Provider.MicrophonePermission = PermissionState.Denied;
        await _vm.Live.OpenPicker();

        Assert.Equal(new[] { "Tone Player", "Noise Maker" }, _vm.Live.Apps.Select(a => a.Name));
        Assert.Equal("System", Assert.Single(_vm.Live.SystemSources).Name);
        Assert.Equal("Test Microphone", Assert.Single(_vm.Live.Inputs).Name);
        Assert.True(_vm.Live.SystemAudioNeedsAsking);
        Assert.False(_vm.Live.AppsReady);
        Assert.True(_vm.Live.MicrophoneDenied);
        Assert.False(_vm.Live.InputsReady);

        Provider.SystemAudioPermission = PermissionState.Granted;
        Provider.MicrophonePermission = PermissionState.Granted;
        await _vm.Live.RefreshSources();
        Assert.True(_vm.Live.AppsReady);
        Assert.True(_vm.Live.InputsReady);
    }

    [Fact]
    public async Task A_source_that_cannot_be_captured_here_shows_the_reason_the_provider_gives()
    {
        const string reason = "Capturing another app's sound is not built into this version yet.";
        Provider.App = new Capability(false, reason);
        Provider.System = new Capability(false, reason);
        await _vm.Live.OpenPicker();
        Assert.Equal(reason, _vm.Live.AppsUnsupportedReason);
        Assert.False(_vm.Live.AppsReady);
        Assert.True(_vm.Live.InputsReady);

        Provider.Input = new Capability(false, "No input devices on this computer.");
        await _vm.Live.RefreshSources();
        Assert.Equal("No input devices on this computer.", _vm.Live.InputsUnsupportedReason);
    }

    [Fact]
    public async Task A_refusal_at_start_shows_the_core_sentence_and_the_picker_stays_open()
    {
        await _vm.Live.OpenPicker();
        Provider.SystemAudioPermission = PermissionState.Denied; // changed in System Settings since the picker was read
        await _vm.Live.SystemSources[0].StartCommand.ExecuteAsync(null);

        Assert.Equal(CaptureController.SystemAudioDeniedSentence, _vm.AlertText);
        Assert.True(_vm.Live.IsPickerOpen);
        Assert.True(_vm.Live.SystemAudioDenied); // and the picker has read the permission again
        Assert.False(_vm.IsLiveView);
    }

    // ---------------------------------------------------------------- the live status

    [Fact]
    public async Task Starting_an_app_shows_it_filling_the_delay_then_on_air_and_stopping_leaves_live()
    {
        await Start("Tone Player");
        Assert.False(_vm.Live.IsPickerOpen);
        Assert.True(_vm.IsLiveView);
        Assert.Equal("Tone Player", _vm.Live.SourceName);
        Assert.Equal(4, _vm.Strips.Count);
        double delay = _vm.Live.DelaySeconds;
        Assert.InRange(delay, 7.8, 12);
        Assert.Equal($"Stems play {delay:0.0} s after Tone Player.", _vm.Live.DelayText);
        Assert.Equal("Not keeping stems", _vm.Live.KeepStemsText);
        Assert.Contains(_vm.Live.Apps, a => a.Name == "Tone Player");

        await Capture(2);
        Assert.True(_vm.Live.IsFilling);
        Assert.Equal(2 / delay, _vm.Live.FillProgress, 1);
        Assert.Equal(StatusKind.Buffering, _vm.Status.Kind);

        await Capture(delay);
        Assert.False(_vm.Live.IsFilling);
        Assert.Equal(StatusKind.Live, _vm.Status.Kind);
        Assert.Equal("Live from Tone Player", _vm.Status.Text);

        // The mixer is the file player's: the shortcut mutes the delayed stem.
        Assert.True(_vm.HandleShortcut(Shortcut.Mute, 4));
        await WaitUntil(() => _feed.Current.Stems[3].Mute, "the mute to reach the player");

        await Stop();
        Assert.False(_vm.IsLiveView);
        Assert.True(_vm.IsEmptyView);
        Assert.True(Provider.LastOpened!.Disposed); // the original is audible again
    }

    [Fact]
    public async Task What_the_capture_reports_shows_in_the_live_status()
    {
        await Start("Tone Player");
        await Capture(1);
        Assert.False(_vm.Live.HasNotice);

        Provider.LastOpened!.Raise(new CaptureEvent(CaptureEventKind.DeviceChanged));
        Frame();
        Assert.True(_vm.Live.HasNotice);
        Assert.False(_vm.Live.NoticeIsWarning);
        Assert.Contains("device changed", _vm.Live.Notice);

        Provider.LastOpened.Raise(new CaptureEvent(CaptureEventKind.SilenceSuspected, "Only silence is arriving. Is the app paused?"));
        Frame();
        Assert.Equal("Only silence is arriving. Is the app paused?", _vm.Live.Notice);
        Assert.True(_vm.Live.NoticeIsWarning);

        await Stop();
        Assert.False(_vm.Live.HasNotice);
    }

    // ---------------------------------------------------------------- keep stems, rewind and the drawer

    [Fact]
    public async Task A_kept_session_rewinds_replays_and_joins_the_library_where_it_plays_like_any_track()
    {
        await KeepStems();
        await Start("Tone Player");
        Assert.True(_vm.Live.KeepingStems);
        Assert.Equal("Keeping stems", _vm.Live.KeepStemsText);
        Assert.True(_vm.Live.CanRewind);

        double delay = _vm.Live.DelaySeconds;
        await Capture(delay + 6);
        Assert.True(_vm.CanPlay);
        Assert.True(_vm.Live.AtLiveEdge);

        // Drag the bar back: it replays inside the session, with the mixer still working.
        await _vm.SeekTo(1.5);
        await WaitUntil(() => !_feed.Current.Live!.AtLiveEdge, "the player to leave the live edge");
        Frame();
        Assert.False(_vm.Live.AtLiveEdge);
        Assert.Equal("Replaying Tone Player", _vm.Status.Text);
        Assert.InRange(_vm.Position, 1.4, 2.5);
        Assert.True(_vm.HandleShortcut(Shortcut.Mute, 2));
        await WaitUntil(() => _feed.Current.Stems[1].Mute, "the mute to reach the player");

        await _vm.Live.BackToLive();
        await WaitUntil(() => _feed.Current.Live!.AtLiveEdge, "the player to follow the edge again");

        await Stop();
        Assert.Contains("Tone Player", _vm.Live.KeptTitle);
        Assert.False(_vm.IsLiveView);

        // The session is in the drawer, marked as captured, and opens like any track.
        var item = Assert.Single(_vm.Library.Items);
        Assert.True(item.IsCapture);
        Assert.True(item.IsComplete);
        await item.LoadCommand.ExecuteAsync(null);
        _ui.Pump();
        Assert.False(_vm.IsLiveView);
        Assert.Equal(item.Track.Id, _feed.Current.Track!.Id);
        Assert.True(_feed.Current.Track.IsCapture);
        Assert.StartsWith("Recorded live session", _vm.Meta);
        Assert.True(_vm.Strips.Count == 4);
        Assert.True(_vm.Strips[1].IsMuted); // the mixer setting from the live session carried over, by stem name
    }

    [Fact]
    public async Task A_session_that_is_not_kept_cannot_be_rewound_and_does_not_reach_the_library()
    {
        await Start("Noise Maker");
        await Capture(_vm.Live.DelaySeconds + 2);
        Assert.False(_vm.Live.CanRewind);

        await _vm.SeekTo(1);
        Assert.Equal(StemSplitter.Core.Player.StemPlayer.RewindNeedsKeptStems, _vm.AlertText);

        await Stop();
        Assert.Null(_vm.Live.KeptTitle);
        await _vm.Library.Refresh();
        Assert.Empty(_vm.Library.Items);
    }

    // ---------------------------------------------------------------- input strip and recording

    [Fact]
    public async Task The_input_strip_and_the_record_button_run_through_the_real_commands()
    {
        await Start("Tone Player");
        await Capture(1);

        // Record: a file is started, the clock runs, and stopping gives the path the reveal link points at.
        await _vm.Recorder.Toggle();
        await WaitUntil(() => _feed.Current.Recording.Active, "recording to start");
        Frame();
        Assert.True(_vm.Recorder.IsRecording);
        await Capture(1);
        await _vm.Recorder.Toggle();
        await WaitUntil(() => !_feed.Current.Recording.Active, "recording to stop");
        Frame();
        Assert.False(_vm.Recorder.IsRecording);
        Assert.True(_vm.Recorder.HasLastFile);
        Assert.EndsWith(".wav", _vm.Recorder.LastFile);
        Assert.StartsWith(Path.Combine(_temp, "recordings"), _vm.Recorder.LastFile);
        Assert.True(File.Exists(_vm.Recorder.LastFile));

        // The reveal link goes to the shell seam, which says plainly when it cannot.
        await _vm.Recorder.RevealCommand.ExecuteAsync(null);
        Assert.Contains("switched off in tests", _vm.AlertText);

        // The input strip lists the devices and turns monitoring on through monitor.set.
        await _vm.Input.RefreshDevices();
        Assert.NotEmpty(_vm.Input.Devices);
        await _vm.Input.ToggleMonitor();
        await WaitUntil(() => _feed.Current.Monitor.On, "monitoring to turn on");
        Frame();
        Assert.True(_vm.Input.IsMonitoring);
        Assert.Equal(_feed.Current.Monitor.Device, _vm.Input.Device);
    }

    private async Task WaitUntil(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            _ui.Pump();
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting for {what}");
            await Task.Delay(10);
        }
    }
}
