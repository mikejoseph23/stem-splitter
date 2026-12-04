#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Library;
using StemSplitter.Core.Live;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;

namespace StemSplitter.Hosting.Tests.Commands;

/// <summary>
/// <c>capture.sources</c>, <c>capture.start</c> and <c>capture.stop</c> through the host's command bus, with a scriptable
/// fake capture provider and the fake audio device on a manual clock: starting a capture switches the player to live
/// mode (the same audio engine and mixer as file playback), stopping returns to the file track that was open.
/// </summary>
public class CaptureCommandTests : IAsyncLifetime
{
    private CommandRig _rig = null!;

    public async ValueTask InitializeAsync() => _rig = await CommandRig.StartAsync(captureSources: true);

    public async ValueTask DisposeAsync() => await _rig.DisposeAsync();

    private FakeCaptureProvider Provider => _rig.App.Host.Get<FakeCaptureProvider>();

    private ManualClock Clock => _rig.App.Host.Get<ManualClock>();

    private Task<PlayerSnapshotWire> Status() => _rig.Ok<PlayerSnapshotWire>("status");

    /// <summary>Moves the manual clock and waits for the session's pump thread to have read what arrived.</summary>
    private async Task Capture(double seconds)
    {
        var before = (await Status()).Live!.SecondsCaptured;
        Clock.Advance(TimeSpan.FromSeconds(seconds));
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while ((await Status()).Live!.SecondsCaptured < before + seconds - 0.05)
        {
            Assert.True(DateTime.UtcNow < deadline, "the capture pump never read the audio that arrived");
            await Task.Delay(10);
        }
    }

    [Fact]
    public void The_three_commands_are_remote_commands_in_the_catalog_with_handlers_in_the_host()
    {
        foreach (var name in new[] { "capture.sources", "capture.start", "capture.stop" })
        {
            Assert.Equal(CommandScope.Remote, CommandCatalog.Get(name).Scope);
            Assert.Contains(_rig.Bus.Catalog, s => s.Name == name);
        }
    }

    [Fact]
    public async Task Sources_lists_what_can_be_captured_in_the_words_the_ui_reads()
    {
        Provider.MicrophonePermission = PermissionState.NotDetermined;
        Provider.SystemAudioPermission = PermissionState.Denied;
        var sources = await _rig.Ok<CaptureSourcesResult>("capture.sources");

        Assert.Equal(
            new[] { ("app", "com.example.tone", "Tone Player"), ("app", "com.example.noise", "Noise Maker"), ("system", "system", "System"), ("input", "mic-1", "Test Microphone") },
            sources.Sources.Select(s => (s.Kind, s.Id, s.Name)));
        Assert.True(sources.App.Supported && sources.System.Supported && sources.Input.Supported);
        Assert.Equal("denied", sources.SystemAudioPermission);
        Assert.Equal("notDetermined", sources.MicrophonePermission);
        Assert.Null(sources.TierRefusal);

        // On the wire the names are the ones the view model's CaptureSourcesResult reads.
        var raw = await _rig.Run("capture.sources");
        Assert.Equal("app", raw.GetProperty("sources")[0].GetProperty("kind").GetString());
        Assert.True(raw.GetProperty("app").GetProperty("supported").GetBoolean());
        Assert.False(raw.TryGetProperty("tierRefusal", out _));
    }

    [Fact]
    public async Task A_host_whose_provider_cannot_capture_says_why_and_lists_nothing()
    {
        await using var off = await CommandRig.StartAsync();
        var sources = await off.Ok<CaptureSourcesResult>("capture.sources");
        Assert.Empty(sources.Sources);
        Assert.Equal(new CapabilityInfo(false, "Capture is switched off in tests."), sources.App);
        Assert.Equal("unsupported", sources.SystemAudioPermission);
        Assert.Equal("Capture is switched off in tests.", await off.Fail("capture.start", new { app = "Anything" }));
        Assert.Equal("Capture is switched off in tests.", await off.Fail("capture.start", new { system = true }));
        Assert.Equal("Capture is switched off in tests.", await off.Fail("capture.start", new { input = "Mic" }));
    }

    [Fact]
    public async Task Starting_a_capture_switches_to_live_mode_and_stopping_returns_to_the_file_track()
    {
        var track = _rig.MakeTrack("song", samples: 441_000, chunk: 441_000);
        await _rig.Ok<LoadResult>("load", new { id = track.Id });
        Assert.Equal(PlayerMode.File, (await Status()).Mode);

        var started = await _rig.Ok<CaptureStartResult>("capture.start", new { app = "Tone Player" });
        Assert.Equal("Tone Player", started.Source);
        Assert.Equal("app", started.Kind);
        Assert.True(started.SourceMuted);
        Assert.False(started.KeepingStems);

        var live = await Status();
        Assert.Equal(PlayerMode.Live, live.Mode);
        Assert.Equal(PlayerStatus.Playing, live.Status);
        Assert.Equal("Tone Player", live.Live!.Source);
        Assert.Equal(started.DelaySeconds, live.Live.DelaySeconds, 3);
        Assert.Null(live.Track); // one thing at a time: the file stopped
        Assert.True(Provider.LastOpened!.Running);
        Assert.True(Provider.LastOpened.Options.MuteSource);

        // The mixer is the file player's: a stem command acts on the delayed stems.
        await _rig.Ok<MixerResult>("stem.mute", new { stem = "drums", on = true });
        Assert.True((await Status()).Stems.Single(s => s.Name == "drums").Mute);
        await Capture(2);

        var stopped = await _rig.Ok<CaptureStopResult>("capture.stop");
        Assert.Equal("Tone Player", stopped.Source);
        Assert.InRange(stopped.SecondsCaptured, 1.9, 2.5);
        Assert.Null(stopped.Kept);
        Assert.Equal(track.Id, stopped.RestoredTrack);
        var after = await Status();
        Assert.Equal(PlayerMode.File, after.Mode);
        Assert.Null(after.Live);
        Assert.Equal(track.Id, after.Track!.Id);
        Assert.False(Provider.LastOpened.Running); // the source is heard again
        Assert.True(Provider.LastOpened.Disposed);
    }

    [Fact]
    public async Task The_picker_starts_a_capture_by_kind_and_id()
    {
        var started = await _rig.Ok<CaptureStartResult>("capture.start", new { kind = "app", id = "com.example.noise" });
        Assert.Equal("Noise Maker", started.Source);
        await _rig.Ok<CaptureStopResult>("capture.stop");

        Assert.Equal("System", (await _rig.Ok<CaptureStartResult>("capture.start", new { kind = "system", id = "system" })).Source);
        await _rig.Ok<CaptureStopResult>("capture.stop");

        Assert.Equal("Test Microphone", (await _rig.Ok<CaptureStartResult>("capture.start", new { kind = "input", id = "mic-1" })).Source);
    }

    [Fact]
    public async Task What_to_capture_must_be_one_clear_thing()
    {
        Assert.Equal("Say what to capture: --app <name>, --system, --input <device> or --simulate <file>.", await _rig.Fail("capture.start"));
        Assert.Equal("Capture one thing at a time: give only one of --app, --system, --input and --simulate.", await _rig.Fail("capture.start", new { app = "Tone Player", system = true }));
        Assert.Equal("\"radio\" is not a kind of source. Use app, system or input.", await _rig.Fail("capture.start", new { kind = "radio", id = "x" }));
        var missing = Path.Combine(_rig.Temp, "missing.wav");
        Assert.Equal($"There is no file at {missing}.", await _rig.Fail("capture.start", new { simulate = missing }));
        Assert.Empty(Provider.Opened);
    }

    [Fact]
    public async Task Load_and_a_second_start_are_refused_while_live_and_stop_with_nothing_running_says_so()
    {
        Assert.Equal("No capture is running.", await _rig.Fail("capture.stop"));
        await _rig.Ok<CaptureStartResult>("capture.start", new { system = true });

        Assert.Equal("A capture of System is already running. Stop it first.", await _rig.Fail("capture.start", new { app = "Tone Player" }));
        var track = _rig.MakeTrack("other");
        Assert.Equal("Stop the live capture before opening a track.", await _rig.Fail("load", new { id = track.Id }));

        // And the model belongs to the session: a file cannot be split meanwhile.
        string file = Path.Combine(_rig.Temp, "a.wav");
        await File.WriteAllTextAsync(file, "x");
        Assert.Contains("A live capture is using the model", await _rig.Fail("split", new { input = file }));

        await _rig.Ok<CaptureStopResult>("capture.stop");
        await _rig.Ok<LoadResult>("load", new { id = track.Id });
    }

    [Fact]
    public async Task Capture_events_and_permissions_reach_the_state_and_the_errors()
    {
        Provider.SystemAudioPermission = PermissionState.Denied;
        Assert.Equal(CaptureController.SystemAudioDeniedSentence, await _rig.Fail("capture.start", new { system = true }));
        Assert.Empty(Provider.Opened);

        Provider.SystemAudioPermission = PermissionState.Granted;
        await _rig.Ok<CaptureStartResult>("capture.start", new { system = true });
        Provider.LastOpened!.Raise(new CaptureEvent(CaptureEventKind.SourceQuit));
        var live = (await Status()).Live!;
        Assert.Equal(CaptureEventKind.SourceQuit, live.NoticeKind);
        Assert.Contains("quit", live.Notice);

        var raw = await _rig.Run("status");
        Assert.Equal("sourceQuit", raw.GetProperty("live").GetProperty("noticeKind").GetString());
    }

    [Fact]
    public async Task An_event_the_capture_raises_while_it_starts_still_reaches_the_state()
    {
        Provider.EventOnStart = new CaptureEvent(CaptureEventKind.SilenceSuspected, "Waiting for Tone Player to play. The capture starts as soon as it does.");
        await _rig.Ok<CaptureStartResult>("capture.start", new { app = "Tone Player" });
        var live = (await Status()).Live!;
        Assert.Equal(CaptureEventKind.SilenceSuspected, live.NoticeKind);
        Assert.StartsWith("Waiting for Tone Player", live.Notice);
    }

    [Fact]
    public async Task A_kept_session_comes_back_as_a_library_track_in_the_stop_result()
    {
        await _rig.Ok<CaptureStartResult>("capture.start", new { app = "Tone Player", keepStems = true });
        await Capture(1.5);
        var stopped = await _rig.Ok<CaptureStopResult>("capture.stop");

        var kept = Assert.IsType<TrackWire>(stopped.Kept);
        Assert.Equal("capture", kept.Kind);
        Assert.StartsWith("Tone Player ", kept.Title);
        Assert.True(kept.Complete);
        Assert.Contains(_rig.App.Library.List(), t => t.Id == kept.Id);
    }
    [Fact]
    public async Task A_kept_live_session_can_be_rewound_and_followed_again_through_the_seek_command()
    {
        await _rig.Ok<CaptureStartResult>("capture.start", new { app = "Tone Player", keepStems = true });
        var delay = (await Status()).Live!.DelaySeconds;
        await Capture(delay + 4);

        await _rig.Ok<TransportResult>("seek", new { seconds = 1.0 });
        var back = await Status();
        Assert.False(back.Live!.AtLiveEdge);
        Assert.InRange(back.Position, 0.9, 1.5);

        await _rig.Ok<TransportResult>("seek", new { seconds = 1.0e6 }); // past the edge: follow it again
        Assert.True((await Status()).Live!.AtLiveEdge);
        await _rig.Ok<CaptureStopResult>("capture.stop");
    }

    [Fact]
    public async Task Rewinding_a_session_that_is_not_kept_says_how_to_keep_it()
    {
        await _rig.Ok<CaptureStartResult>("capture.start", new { app = "Tone Player" });
        await Capture((await Status()).Live!.DelaySeconds + 2);
        Assert.Equal(StemPlayer.RewindNeedsKeptStems, await _rig.Fail("seek", new { seconds = 0.2 }));
        await _rig.Ok<CaptureStopResult>("capture.stop");
    }
}
