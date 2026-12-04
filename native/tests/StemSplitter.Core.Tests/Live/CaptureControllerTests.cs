#pragma warning disable xUnit1051 // short tests on a manual clock: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Engine;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Library;
using StemSplitter.Core.Live;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Core.Settings;
using StemSplitter.Core.Tests.Models;

namespace StemSplitter.Core.Tests.Live;

/// <summary>
/// The capture controller over a real player, job manager and live session factory, a fake capture provider and the
/// fake audio engine, all on one manual clock with no session threads: <see cref="CaptureRig.Step"/> moves the clock
/// and runs one capture pump, one worker pass and one feeder step.
/// </summary>
internal sealed class CaptureRig : IDisposable
{
    public const int Rate = 44100;

    public CaptureRig(int segment = 8820, bool keepStems = false)
    {
        Jobs = new JobRig(chunkSamples: 1000);
        Paths = new ModelTestPaths();
        Clock = new ManualClock();
        Audio = new FakeAudioEngine(Clock);
        Settings = new SettingsStore(Paths, new SettingsStoreOptions { FlushDelay = TimeSpan.Zero });
        Settings.KeepLiveStems = keepStems;
        Tier = new TierPolicyHolder(TierPolicyHolder.Gpu);
        Player = new StemPlayer(Jobs.Library, Jobs.Manager, Audio, Settings, Tier, new PlayerOptions { RunFeeder = false });
        Model = new FakeWindowModel(segmentSamples: segment);
        // One capture block per 10 ms step, so the live edge read at any step is exact.
        Provider = new FakeCaptureProvider(Clock) { PeriodFrames = Rate / 100 };
        Permissions = new ScriptedPermissions(Provider);
        var factory = new LiveSessionFactory(() => Model, Tier, null, Jobs.Library, Settings, Jobs.Decoder, Clock,
            new LiveSessionOptions { RunThreads = false });
        Controller = new CaptureController(Provider, factory, Player, Jobs.Manager, Permissions, Tier);
    }

    public JobRig Jobs { get; }
    public ModelTestPaths Paths { get; }
    public ManualClock Clock { get; }
    public FakeAudioEngine Audio { get; }
    public SettingsStore Settings { get; }
    public TierPolicyHolder Tier { get; }
    public StemPlayer Player { get; }
    public IWindowModel Model { get; set; }
    public FakeCaptureProvider Provider { get; }
    public ScriptedPermissions Permissions { get; }
    public CaptureController Controller { get; }

    public PlayerSnapshot Now => Player.Current;

    public Task<CaptureStarted> StartApp(string name = "Tone Player", bool? keep = null) =>
        Controller.StartAsync(new CaptureRequest(CaptureKind.App, Name: name, KeepStems: keep));

    /// <summary>Moves the clock and runs one pump, one worker pass and one feeder step.</summary>
    public void Step(int frames = Rate / 100)
    {
        Clock.Advance(TimeSpan.FromTicks((long)Math.Round(frames * 10_000_000.0 / Rate)));
        if (Controller.Session is { } session)
        {
            session.PumpCapture();
            session.RunWorker();
        }
        Player.Pump();
    }

    public void Run(double seconds)
    {
        for (int i = 0; i < (int)Math.Round(seconds * 100); i++) Step();
    }

    public void Dispose()
    {
        Controller.ShutDownAsync().GetAwaiter().GetResult();
        Player.Dispose();
        Settings.Dispose();
        Jobs.Dispose();
        Paths.Dispose();
    }

    /// <summary>A permissions seam that answers a request the way the test says, and tells the provider.</summary>
    internal sealed class ScriptedPermissions(FakeCaptureProvider provider) : IPermissions
    {
        public Capability Support { get; set; } = Capability.Yes;
        public PermissionState AnswerToRequest { get; set; } = PermissionState.Granted;
        public List<PermissionKind> Requested { get; } = new();

        public Capability Supports(PermissionKind kind) => Support;

        public Task<PermissionState> CheckAsync(PermissionKind kind) =>
            Task.FromResult(kind == PermissionKind.Microphone ? provider.MicrophonePermission : provider.SystemAudioPermission);

        public Task<PermissionState> RequestAsync(PermissionKind kind)
        {
            Requested.Add(kind);
            if (kind == PermissionKind.Microphone) provider.MicrophonePermission = AnswerToRequest;
            else provider.SystemAudioPermission = AnswerToRequest;
            return Task.FromResult(AnswerToRequest);
        }
    }
}

public class CaptureControllerTests : IDisposable
{
    private readonly CaptureRig _rig = new();

    public void Dispose() => _rig.Dispose();

    private async Task<string> Refusal(Task task)
    {
        var ex = await Assert.ThrowsAsync<PlayerRefusedException>(() => task);
        return ex.Message;
    }

    // ----------------------------------------------------------------------------------------------- sources

    [Fact]
    public async Task Sources_lists_the_targets_the_capabilities_and_the_permission_states()
    {
        _rig.Provider.Input = Capability.No("No microphone here.");
        _rig.Provider.SystemAudioPermission = PermissionState.NotDetermined;
        var sources = await _rig.Controller.SourcesAsync();

        Assert.Equal(new[] { "Tone Player", "Noise Maker", "System", "Test Microphone" }, sources.Targets.Select(t => t.DisplayName));
        Assert.True(sources.App.Supported);
        Assert.True(sources.System.Supported);
        Assert.Equal(Capability.No("No microphone here."), sources.Input);
        Assert.Equal(PermissionState.NotDetermined, sources.SystemAudioPermission);
        Assert.Equal(PermissionState.Unsupported, sources.MicrophonePermission); // an unsupported kind is not asked about
        Assert.Null(sources.TierRefusal);
    }

    [Fact]
    public async Task Sources_carries_the_tiers_refusal()
    {
        _rig.Tier.Set(new TierPolicy(HardwareTier.Cpu, false, false, "split first", "This machine is too slow for live capture."));
        Assert.Equal("This machine is too slow for live capture.", (await _rig.Controller.SourcesAsync()).TierRefusal);
    }

    // ---------------------------------------------------------------------------------------- start and stop

    [Fact]
    public async Task Starting_an_app_switches_the_player_to_live_silences_the_source_and_keeps_files_off_the_model()
    {
        var started = await _rig.StartApp();

        Assert.Equal("Tone Player", started.Source);
        Assert.Equal("app", started.Kind);
        Assert.True(started.SourceMuted);
        Assert.False(started.KeepingStems);
        var stream = _rig.Provider.LastOpened!;
        Assert.Equal("com.example.tone", stream.Target.Id);
        Assert.True(stream.Options.MuteSource);
        Assert.True(stream.Running);
        Assert.True(_rig.Jobs.Manager.IsPaused);
        Assert.True(_rig.Controller.IsLive);

        var now = _rig.Now;
        Assert.Equal(PlayerMode.Live, now.Mode);
        Assert.Equal(PlayerStatus.Playing, now.Status);
        Assert.Equal("Tone Player", now.Live!.Source);
        Assert.Equal(started.DelaySeconds, now.Live.DelaySeconds, 6);
        Assert.Equal(4, now.Stems.Count);
    }

    [Fact]
    public async Task Stopping_ends_the_capture_gives_the_model_back_and_leaves_live_mode()
    {
        await _rig.StartApp();
        _rig.Run(3);

        var stopped = await _rig.Controller.StopAsync();

        Assert.Equal("Tone Player", stopped.Source);
        Assert.Equal(3.0, stopped.SecondsCaptured, 1);
        Assert.Null(stopped.Kept);
        Assert.Null(stopped.RestoredTrack);
        var stream = _rig.Provider.LastOpened!;
        Assert.False(stream.Running); // the source is heard again
        Assert.True(stream.Disposed);
        Assert.False(_rig.Jobs.Manager.IsPaused);
        Assert.False(_rig.Controller.IsLive);
        Assert.Equal(PlayerMode.File, _rig.Now.Mode);
        Assert.Null(_rig.Now.Live);
        Assert.Equal(PlayerStatus.Empty, _rig.Now.Status);
    }

    [Fact]
    public async Task What_plays_is_what_was_captured_D_seconds_ago_through_the_players_own_mixer()
    {
        var started = await _rig.StartApp();
        _rig.Run(5);

        var tap = new List<float>();
        var buf = new float[8192];
        int n;
        while ((n = _rig.Audio.ReadRecordTap(buf)) > 0) tap.AddRange(buf.AsSpan(0, n * 2).ToArray());

        long d = (long)Math.Ceiling(started.DelaySeconds * CaptureRig.Rate);
        var input = _rig.Provider.Audio;
        Assert.All(tap.Take((int)(d * 2)), v => Assert.Equal(0f, v)); // the first D seconds are silence
        // After that frame j is input frame j - D (the fake model splits into four equal stems that sum back).
        for (long j = d + 100; j < tap.Count / 2; j += 997)
            Assert.Equal(input[(j - d) * 2], tap[(int)(j * 2)], 4);
        Assert.True(tap.Count / 2 > d + 10000);

        // The mixer acts on the delayed stems exactly as in file mode: mute all four and the output is silent.
        foreach (var stem in _rig.Now.Stems) _rig.Player.SetStemMute(stem.Name, true);
        _rig.Step();
        tap.Clear();
        _rig.Run(0.5);
        while ((n = _rig.Audio.ReadRecordTap(buf)) > 0) tap.AddRange(buf.AsSpan(0, n * 2).ToArray());
        Assert.All(tap, v => Assert.Equal(0f, v));
    }

    [Fact]
    public async Task The_file_track_that_was_open_comes_back_paused_where_it_was()
    {
        var info = _rig.Jobs.Manager.Submit(_rig.Jobs.Source(seed: 5, length: 40000));
        _rig.Jobs.Manager.Start();
        _rig.Jobs.WaitIdle();
        await _rig.Player.LoadTrackAsync(info.Id);
        _rig.Player.Seek(0.2);
        _rig.Player.Play();
        Assert.Equal(PlayerStatus.Playing, _rig.Now.Status);

        await _rig.StartApp();
        Assert.Equal(PlayerMode.Live, _rig.Now.Mode);
        Assert.Null(_rig.Now.Track); // one thing at a time: the file stopped
        _rig.Run(1);
        var stopped = await _rig.Controller.StopAsync();

        Assert.Equal(info.Id, stopped.RestoredTrack);
        var now = _rig.Now;
        Assert.Equal(PlayerMode.File, now.Mode);
        Assert.Equal(info.Id, now.Track!.Id);
        Assert.NotEqual(PlayerStatus.Playing, now.Status); // loaded and waiting: playback never starts by itself
        Assert.InRange(now.Position, 0.19, 0.21);
    }

    [Fact]
    public async Task A_file_chunk_never_runs_the_model_while_a_session_is_live_and_the_rest_runs_after_it()
    {
        var info = _rig.Jobs.Manager.Submit(_rig.Jobs.Source(seed: 6, length: 20_000)); // 20 chunks
        var gate = _rig.Jobs.Separator.Arm();
        _rig.Jobs.Manager.Start();
        gate.WaitEntered(); // chunk 0 is in the model

        var starting = _rig.StartApp();
        await Task.Delay(150);
        Assert.False(starting.IsCompleted, "the session must wait for the chunk in the model before it opens anything");
        Assert.Empty(_rig.Provider.Opened);

        gate.Open();
        await starting;
        int calls = _rig.Jobs.Separator.Calls.Count;
        Assert.True(calls >= 1);
        _rig.Run(2);
        await Task.Delay(100);
        Assert.Equal(calls, _rig.Jobs.Separator.Calls.Count); // no file chunk ran during the session

        await _rig.Controller.StopAsync();
        _rig.Jobs.WaitIdle();
        Assert.True(_rig.Jobs.Library.Info(info.Id).Complete); // and the track finished afterwards
    }

    [Fact]
    public async Task A_session_that_keeps_its_stems_is_added_to_the_library_when_it_stops()
    {
        await _rig.StartApp(keep: true);
        _rig.Run(3);
        var stopped = await _rig.Controller.StopAsync();

        var kept = Assert.IsType<TrackInfo>(stopped.Kept);
        Assert.Equal(TrackKind.Capture, kept.Kind);
        Assert.StartsWith("Tone Player ", kept.Title);
        Assert.True(_rig.Jobs.Library.Info(kept.Id).Complete);
    }

    [Fact]
    public async Task Simulate_plays_a_file_into_a_session_as_if_it_were_captured()
    {
        string file = _rig.Jobs.Source(seed: 3, length: 60_000);
        var started = await _rig.Controller.StartAsync(new CaptureRequest(null, SimulatePath: file));

        Assert.Equal("simulate", started.Kind);
        Assert.False(started.SourceMuted);
        Assert.Equal("track-3-60000", started.Source); // named after the file
        Assert.Empty(_rig.Provider.Opened);            // no provider, no OS
        Assert.Equal(PlayerMode.Live, _rig.Now.Mode);
        _rig.Run(1);
        Assert.InRange(_rig.Now.Live!.SecondsCaptured, 0.99, 1.01);
        await _rig.Controller.StopAsync();
        Assert.Equal(PlayerMode.File, _rig.Now.Mode);
    }

    // ----------------------------------------------------------------------------------------------- refusals

    [Fact]
    public async Task Starting_twice_and_stopping_with_nothing_running_are_refused_in_plain_words()
    {
        Assert.Equal("No capture is running.", await Refusal(_rig.Controller.StopAsync()));
        await _rig.StartApp();
        Assert.Equal("A capture of Tone Player is already running. Stop it first.", await Refusal(_rig.StartApp("Noise Maker")));
        Assert.Single(_rig.Provider.Opened);
    }

    [Fact]
    public async Task The_cpu_tier_refuses_with_its_reason_before_anything_is_opened_or_paused()
    {
        _rig.Tier.Set(new TierPolicy(HardwareTier.Cpu, false, false, "split first", "This machine is too slow for live capture."));
        Assert.Equal("This machine is too slow for live capture.", await Refusal(_rig.StartApp()));
        Assert.Empty(_rig.Provider.Opened);
        Assert.False(_rig.Jobs.Manager.IsPaused);
    }

    [Fact]
    public async Task A_kind_the_provider_cannot_capture_answers_with_its_reason()
    {
        _rig.Provider.App = Capability.No("Capturing app or system audio is not built yet.");
        Assert.Equal("Capturing app or system audio is not built yet.", await Refusal(_rig.StartApp()));
        Assert.Empty(_rig.Provider.Opened);
        Assert.False(_rig.Jobs.Manager.IsPaused);
        Assert.False(_rig.Controller.IsLive);
    }

    [Fact]
    public async Task A_denied_permission_is_refused_with_where_to_turn_it_on_and_nothing_is_opened()
    {
        _rig.Provider.SystemAudioPermission = PermissionState.Denied;
        Assert.Equal(CaptureController.SystemAudioDeniedSentence, await Refusal(_rig.StartApp()));

        _rig.Provider.MicrophonePermission = PermissionState.Denied;
        Assert.Equal(InputMonitor.DeniedSentence, await Refusal(_rig.Controller.StartAsync(new CaptureRequest(CaptureKind.InputDevice, Name: "Test Microphone"))));
        Assert.Empty(_rig.Provider.Opened);
        Assert.Empty(_rig.Permissions.Requested); // a denial is never re-asked
    }

    [Fact]
    public async Task A_permission_never_asked_is_requested_once_and_the_capture_goes_ahead_when_it_is_granted()
    {
        _rig.Provider.SystemAudioPermission = PermissionState.NotDetermined;
        _rig.Permissions.AnswerToRequest = PermissionState.Granted;
        await _rig.StartApp();
        Assert.Equal(new[] { PermissionKind.SystemAudio }, _rig.Permissions.Requested);
        Assert.True(_rig.Controller.IsLive);
    }

    [Fact]
    public async Task A_prompt_the_person_dismisses_leaves_the_capture_unstarted()
    {
        _rig.Provider.SystemAudioPermission = PermissionState.NotDetermined;
        _rig.Permissions.AnswerToRequest = PermissionState.NotDetermined;
        Assert.Equal(CaptureController.SystemAudioDeniedSentence, await Refusal(_rig.StartApp()));
        Assert.Empty(_rig.Provider.Opened);

        // Where this build cannot ask at all, the state stays "not asked" and the answer is the same.
        _rig.Permissions.Support = Capability.No("No prompts here.");
        Assert.Equal(CaptureController.SystemAudioDeniedSentence, await Refusal(_rig.StartApp()));
        Assert.Single(_rig.Permissions.Requested);
    }

    [Theory]
    [InlineData("Tone Player", "com.example.tone")]
    [InlineData("tone player", "com.example.tone")]
    [InlineData("noise", "com.example.noise")]   // one app contains it
    [InlineData("com.example.noise", "com.example.noise")] // the id the picker sends
    public async Task An_app_is_found_by_name_by_a_unique_part_of_its_name_or_by_id(string asked, string id)
    {
        await _rig.StartApp(asked);
        Assert.Equal(id, _rig.Provider.LastOpened!.Target.Id);
    }

    [Fact]
    public async Task An_unknown_or_ambiguous_app_is_refused_and_the_message_lists_the_choices()
    {
        Assert.Equal("There is no app called \"Radio\" to capture. Available: Tone Player, Noise Maker.", await Refusal(_rig.StartApp("Radio")));

        _rig.Provider.Targets.Add(new CaptureTarget(CaptureKind.App, "com.example.tone2", "Tone Recorder"));
        Assert.Equal("More than one app matches \"Tone\": Tone Player, Tone Recorder. Use a longer name.", await Refusal(_rig.StartApp("Tone")));

        _rig.Provider.Targets.RemoveAll(t => t.Kind == CaptureKind.App);
        Assert.Equal("There is no app called \"Tone Player\" to capture. No app is playing audio right now.", await Refusal(_rig.StartApp()));
        Assert.Empty(_rig.Provider.Opened);
    }

    [Fact]
    public async Task System_and_input_devices_are_captured_too()
    {
        await _rig.Controller.StartAsync(new CaptureRequest(CaptureKind.System));
        Assert.Equal("System", _rig.Now.Live!.Source);
        await _rig.Controller.StopAsync();

        await _rig.Controller.StartAsync(new CaptureRequest(CaptureKind.InputDevice, Id: "mic-1"));
        Assert.Equal("Test Microphone", _rig.Now.Live!.Source);
    }

    [Fact]
    public async Task An_input_capture_has_the_engine_open_that_device_and_leaves_the_saved_choice_alone()
    {
        _rig.Provider.Targets.Add(new CaptureTarget(CaptureKind.InputDevice, "fake-in", "Fake Input"));
        Assert.Null(_rig.Settings.InputDevice);

        await _rig.Controller.StartAsync(new CaptureRequest(CaptureKind.InputDevice, Id: "fake-in"));
        _rig.Step();

        Assert.Equal("fake-in", _rig.Audio.OpenConfig!.InputDeviceId);
        Assert.Null(_rig.Settings.InputDevice);        // the capture's device is not the user's monitoring choice
        Assert.False(_rig.Now.Monitor.On);             // and nothing is routed straight to the output

        await _rig.Controller.StopAsync();
        Assert.Null(_rig.Audio.OpenConfig?.InputDeviceId); // the microphone is released with the capture
    }

    [Fact]
    public async Task A_system_capture_the_provider_reads_through_the_engine_holds_its_target_open_as_the_input()
    {
        // Linux: the system's sound is a monitor source, which the engine opens like a microphone.
        _rig.Provider.ThroughAudioEngine.Add(CaptureKind.System);
        _rig.Provider.Targets.RemoveAll(t => t.Kind == CaptureKind.System);
        _rig.Provider.Targets.Add(new CaptureTarget(CaptureKind.System, "fake-in", "System")); // an input the engine lists

        await _rig.Controller.StartAsync(new CaptureRequest(CaptureKind.System));
        _rig.Step();

        Assert.Equal("fake-in", _rig.Audio.OpenConfig!.InputDeviceId);
        Assert.False(_rig.Now.Monitor.On);
        await _rig.Controller.StopAsync();
        Assert.Null(_rig.Audio.OpenConfig?.InputDeviceId);
    }

    [Fact]
    public async Task An_app_capture_never_opens_an_input_device()
    {
        await _rig.StartApp();
        _rig.Step();
        Assert.Null(_rig.Audio.OpenConfig?.InputDeviceId);
    }

    // ---------------------------------------------------------------------------------- events and failures

    [Fact]
    public async Task Capture_events_are_shown_in_the_live_block_of_the_state()
    {
        await _rig.StartApp();
        var stream = _rig.Provider.LastOpened!;
        Assert.Null(_rig.Now.Live!.Notice);

        stream.Raise(new CaptureEvent(CaptureEventKind.SilenceSuspected));
        Assert.Equal(CaptureEventKind.SilenceSuspected, _rig.Now.Live!.NoticeKind);
        Assert.Contains("silence", _rig.Now.Live.Notice!, StringComparison.OrdinalIgnoreCase);

        stream.Raise(new CaptureEvent(CaptureEventKind.DeviceChanged, "The output device changed to Headphones."));
        Assert.Equal("The output device changed to Headphones.", _rig.Now.Live!.Notice);
        Assert.Equal(CaptureEventKind.DeviceChanged, _rig.Now.Live.NoticeKind);

        stream.Raise(new CaptureEvent(CaptureEventKind.SourceQuit));
        Assert.Contains("quit", _rig.Now.Live!.Notice!);

        await _rig.Controller.StopAsync();
        Assert.Null(_rig.Now.Live); // the notice goes with the session
    }

    [Fact]
    public async Task A_separation_failure_puts_the_player_in_error_until_the_capture_is_stopped()
    {
        _rig.Model = new ThrowingModel(new FakeWindowModel(segmentSamples: 8820), failOnWindow: 1);
        await _rig.StartApp();
        _rig.Run(1); // the first window is complete after 8820 samples: the second run fails

        var now = _rig.Now;
        Assert.Equal(PlayerStatus.Error, now.Status);
        Assert.Equal(PlayerMode.Live, now.Mode);
        Assert.Contains("window 1", now.Error);
        var refused = Assert.Throws<PlayerRefusedException>(() => _rig.Player.Play());
        Assert.Contains("window 1", refused.Message);

        await _rig.Controller.StopAsync();
        Assert.Null(_rig.Now.Error);
        Assert.Equal(PlayerMode.File, _rig.Now.Mode);
        Assert.False(_rig.Jobs.Manager.IsPaused);
    }

    [Fact]
    public async Task A_start_that_fails_once_the_source_is_open_puts_everything_back()
    {
        var info = _rig.Jobs.Manager.Submit(_rig.Jobs.Source(seed: 8, length: 3000));
        _rig.Jobs.Manager.Start();
        _rig.Jobs.WaitIdle();
        await _rig.Player.LoadTrackAsync(info.Id);

        _rig.Audio.SimulateDeviceLost(); // the player cannot play: EnterLive refuses after the capture is open
        var message = await Refusal(_rig.StartApp());

        Assert.Equal(FakeAudioEngine.LostReason, message);
        var stream = _rig.Provider.LastOpened!;
        Assert.False(stream.Running);
        Assert.True(stream.Disposed); // the original is audible again
        Assert.False(_rig.Jobs.Manager.IsPaused);
        Assert.False(_rig.Controller.IsLive);
        Assert.Equal(PlayerMode.File, _rig.Now.Mode);
        Assert.Equal(info.Id, _rig.Now.Track!.Id); // the track that was open is open again
    }

    [Fact]
    public async Task A_source_that_cannot_be_opened_leaves_the_player_and_the_jobs_as_they_were()
    {
        var info = _rig.Jobs.Manager.Submit(_rig.Jobs.Source(seed: 9, length: 3000));
        _rig.Jobs.Manager.Start();
        _rig.Jobs.WaitIdle();
        await _rig.Player.LoadTrackAsync(info.Id);
        _rig.Player.Play();

        _rig.Provider.OpenFailure = new NotSupportedException("The tap could not be created.");
        await Assert.ThrowsAsync<NotSupportedException>(() => _rig.StartApp());

        Assert.False(_rig.Jobs.Manager.IsPaused);
        Assert.Equal(PlayerStatus.Playing, _rig.Now.Status); // the file kept playing
        Assert.Equal(info.Id, _rig.Now.Track!.Id);
    }

    [Fact]
    public async Task Shutting_down_stops_a_running_session_and_keeps_it()
    {
        using var rig = new CaptureRig(keepStems: true);
        await rig.StartApp();
        rig.Run(2);

        await rig.Controller.ShutDownAsync();

        Assert.False(rig.Controller.IsLive);
        Assert.False(rig.Jobs.Manager.IsPaused);
        Assert.True(rig.Provider.LastOpened!.Disposed);
        Assert.Single(rig.Jobs.Library.List(), t => t.Kind == TrackKind.Capture);
    }

    /// <summary>A model that works until its Nth window, then throws.</summary>
    private sealed class ThrowingModel(IWindowModel inner, int failOnWindow) : IWindowModel
    {
        private int _n;

        public ModelDescriptor Descriptor => inner.Descriptor;

        public void Infer(ReadOnlySpan<float> mix, Span<float> stems)
        {
            if (_n++ == failOnWindow) throw new EngineException($"the model failed on window {failOnWindow}");
            inner.Infer(mix, stems);
        }

        public void Dispose() { }
    }
}
