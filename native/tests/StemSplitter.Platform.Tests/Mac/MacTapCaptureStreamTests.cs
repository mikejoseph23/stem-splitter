#pragma warning disable xUnit1051 // short tests on a manual clock: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Platform;
using StemSplitter.Platform.Mac.Capture;

namespace StemSplitter.Platform.Tests;

/// <summary>
/// The macOS tap stream over a fake shim and a manual clock: which processes it taps, how it follows an app that starts
/// helpers or quits, what it does when the output device changes, and when it tells the user nothing is arriving. The
/// shim itself (a real tap, the real permission) is exercised by the hardware lane.
/// </summary>
public class MacTapCaptureStreamTests
{
    private const int Own = 4242;
    private static readonly CaptureTarget Music = new(CaptureKind.App, "com.example.music", "Music Player");
    private static readonly CaptureTarget System = new(CaptureKind.System, "system", "System");

    private readonly FakeMacNative _native = new();
    private readonly ManualTime _time = new();
    private readonly List<CaptureEvent> _events = new();

    private MacStreamOptions Options(bool monitor = false) => new()
    {
        RunMonitor = monitor,
        OwnPid = Own,
        // Start returns after this long whether or not the OS call has come back. The fake call returns at once, so a long
        // wait costs nothing; a short real-time one made a slow machine (a 4 vCPU VM) return before the worker thread had
        // started, and the capture then said it was waiting for the permission prompt. The tests that block the start use Blocked().
        StartWait = TimeSpan.FromSeconds(30),
        RebuildSettle = TimeSpan.FromMilliseconds(300),
        RetryAfter = TimeSpan.FromSeconds(2),
    };

    private MacStreamOptions Blocked() => Options() with { StartWait = TimeSpan.FromMilliseconds(100) };

    private MacTapCaptureStream Open(CaptureTarget target, bool mute = true, MacStreamOptions? options = null)
    {
        var stream = new MacTapCaptureStream(_native, target, new CaptureOptions(mute), options ?? Options(), _time);
        stream.Changed += e => _events.Add(e);
        return stream;
    }

    private void Playing(params uint[] ids)
    {
        _native.Processes.Clear();
        foreach (var id in ids) _native.Add(id, 100 + (int)id, Music.Id, "Music Player " + id);
    }

    private static MacTapStats Sound(ulong callbacks, float peak) =>
        new(callbacks, 0, callbacks * 512, 0, 1_000_000_000, 1_000_000_000, 1_000_000_000, peak, true);

    private static MacTapStats Stats(ulong callbacks, ulong nowNs, ulong lastNonzeroNs, ulong zero = 0) =>
        new(callbacks, zero, callbacks * 512, 0, nowNs, nowNs, lastNonzeroNs, 0, true);

    // ------------------------------------------------------------------------------------------ targets

    [Fact]
    public void An_app_is_tapped_by_all_its_processes_and_its_source_is_muted_by_default()
    {
        Playing(7, 9, 12);
        _native.Add(30, 500, "com.example.other", "Other");
        using var stream = Open(Music);

        var tap = _native.Last!;
        Assert.False(tap.Global);
        Assert.True(tap.Mute);
        Assert.Equal([7u, 9u, 12u], tap.Processes);
        Assert.Equal(new AudioFormat(48000, 2), stream.Format);
    }

    [Fact]
    public void The_source_is_left_playing_when_muting_is_off()
    {
        Playing(7);
        using var stream = Open(Music, mute: false);
        Assert.False(_native.Last!.Mute);
    }

    [Fact]
    public void The_whole_system_always_excludes_this_apps_own_process()
    {
        _native.Self = 55;
        using var stream = Open(System);
        Assert.True(_native.Last!.Global);
        Assert.Equal([55u], _native.Last.Processes);
    }

    [Fact]
    public void A_system_capture_started_before_this_app_has_a_process_object_learns_it_once_audio_runs()
    {
        _native.Self = 0;
        using var stream = Open(System);
        Assert.Empty(_native.Last!.Processes);

        _native.Self = 55; // starting the capture made this app a Core Audio client
        stream.Start();
        Assert.Equal([55u], _native.Last.Processes);
    }

    [Fact]
    public void An_open_app_with_no_audio_process_yet_waits_without_a_tap_at_the_output_rate()
    {
        _native.Apps.Add(new MacRunningApp(100, Music.Id, "Music Player"));
        _native.OutputRate = 44100;
        using var stream = Open(Music);
        Assert.Empty(_native.Taps);
        Assert.Equal(new AudioFormat(44100, 2), stream.Format);

        stream.Start();
        Assert.Empty(_native.Taps);
        stream.Poll();
        var e = Assert.Single(_events);
        Assert.Equal(CaptureEventKind.SilenceSuspected, e.Kind);
        Assert.Equal("Waiting for Music Player to play. The capture starts as soon as it does.", e.Message);
        Assert.Equal([100], _native.LastWatch!.Pids); // its quitting is listened for

        stream.Poll();
        Assert.Single(_events); // said once
        Assert.Equal(0, stream.Read(new float[8]));
    }

    [Fact]
    public void The_tap_is_made_when_the_waiting_app_opens_audio_and_its_first_sound_ends_the_wait()
    {
        _native.Apps.Add(new MacRunningApp(100, Music.Id, "Music Player"));
        using var stream = Open(Music);
        stream.Start();
        stream.Poll();

        Playing(7); // a helper opened audio
        _native.LastWatch!.Raise(MacWatchEvents.ProcessListChanged);
        stream.Poll();
        var tap = Assert.Single(_native.Taps);
        Assert.True(tap.Started);
        Assert.False(tap.Global);
        Assert.True(tap.Mute);
        Assert.Equal([7u], tap.Processes);
        Assert.Single(_events); // still waiting: nothing has sounded yet

        tap.CurrentStats = Sound(10, peak: 0);
        stream.Poll();
        Assert.Single(_events);

        tap.CurrentStats = Sound(20, peak: 0.3f);
        tap.Push(0.1f, 0.2f);
        stream.Poll();
        Assert.Equal(2, _events.Count);
        Assert.Equal(CaptureEventKind.FormatChanged, _events[1].Kind);
        Assert.Equal("Music Player is playing; the capture has started.", _events[1].Message);
        var read = new float[2];
        Assert.Equal(2, stream.Read(read));
        Assert.Equal([0.1f, 0.2f], read);
    }

    [Fact]
    public void Helpers_the_app_starts_later_join_the_tap_made_while_waiting()
    {
        _native.Apps.Add(new MacRunningApp(100, Music.Id, "Music Player"));
        using var stream = Open(Music);
        stream.Start();
        Playing(7);
        _native.LastWatch!.Raise(MacWatchEvents.ProcessListChanged);
        stream.Poll();

        _native.Add(20, 777, Music.Id, "Music Player Helper"); // a new tab
        _native.Add(30, 500, "com.example.other", "Other");
        _native.LastWatch.Raise(MacWatchEvents.ProcessListChanged);
        stream.Poll();

        var tap = Assert.Single(_native.Taps);
        Assert.Equal([7u, 20u], tap.Processes);
    }

    [Fact]
    public void A_tap_made_while_waiting_at_another_rate_is_converted_to_the_rate_the_stream_started_with()
    {
        _native.Apps.Add(new MacRunningApp(100, Music.Id, "Music Player"));
        _native.OutputRate = 24000;
        using var stream = Open(Music);
        stream.Start();
        Playing(7); // the tap comes up at 48 kHz
        _native.LastWatch!.Raise(MacWatchEvents.ProcessListChanged);
        stream.Poll();

        Assert.Equal(new AudioFormat(24000, 2), stream.Format);
        _native.Last!.Push(new float[400]); // 200 frames at 48 kHz
        int got = stream.Read(new float[1000]);
        Assert.InRange(got / 2, 90, 100);
    }

    [Fact]
    public void A_waiting_app_that_quits_is_said_plainly_and_is_followed_when_it_comes_back_and_plays()
    {
        _native.Apps.Add(new MacRunningApp(100, Music.Id, "Music Player"));
        using var stream = Open(Music);
        stream.Start();
        stream.Poll();

        _native.Apps.Clear();
        _native.LastWatch!.Raise(MacWatchEvents.Exited);
        stream.Poll();
        Assert.Equal(2, _events.Count);
        Assert.Equal(CaptureEventKind.SourceQuit, _events[1].Kind);
        Assert.StartsWith("Music Player quit.", _events[1].Message);

        _native.Apps.Add(new MacRunningApp(300, Music.Id, "Music Player"));
        Playing(7);
        _native.LastWatch.Raise(MacWatchEvents.ProcessListChanged);
        stream.Poll();
        Assert.Single(_native.Taps);
        Assert.Equal(CaptureEventKind.FormatChanged, _events[^1].Kind);
        Assert.Contains("playing again", _events[^1].Message);
    }

    [Fact]
    public void An_app_whose_audio_processes_close_while_it_stays_open_waits_again_rather_than_quitting()
    {
        Playing(7);
        _native.Apps.Add(new MacRunningApp(100, Music.Id, "Music Player"));
        using var stream = Open(Music);
        stream.Start();
        stream.Poll();
        Assert.Empty(_events);

        _native.Processes.Clear(); // the browser closed its audio helper
        _native.Last!.Raise(MacTapEvent.ProcessListChanged);
        stream.Poll();
        var e = Assert.Single(_events);
        Assert.Equal(CaptureEventKind.SilenceSuspected, e.Kind);
        Assert.StartsWith("Waiting for Music Player", e.Message);
        Assert.Single(_native.Taps); // the tap stays, to be pointed at the next helper
    }

    [Fact]
    public void A_chosen_app_that_has_audio_open_but_is_paused_waits_until_sound_arrives()
    {
        _native.Add(7, 107, Music.Id, "Music Player", output: false);
        _native.Apps.Add(new MacRunningApp(107, Music.Id, "Music Player"));
        using var stream = Open(Music);
        stream.Start();
        var tap = Assert.Single(_native.Taps);
        tap.CurrentStats = Sound(5, peak: 0);
        stream.Poll();
        Assert.StartsWith("Waiting for Music Player", Assert.Single(_events).Message);

        tap.CurrentStats = Sound(10, peak: 0.5f);
        stream.Poll();
        Assert.Equal("Music Player is playing; the capture has started.", _events[^1].Message);
    }

    [Fact]
    public void Stopping_a_waiting_capture_removes_its_listener_and_makes_no_tap()
    {
        _native.Apps.Add(new MacRunningApp(100, Music.Id, "Music Player"));
        var stream = Open(Music);
        stream.Start();
        stream.Stop();
        Assert.True(_native.LastWatch!.Disposed);
        Playing(7);
        stream.Poll();
        Assert.Empty(_native.Taps);
        stream.Dispose();
    }

    [Fact]
    public void A_tap_the_os_refuses_for_a_waiting_app_is_reported_once_and_tried_again_later()
    {
        _native.Apps.Add(new MacRunningApp(100, Music.Id, "Music Player"));
        using var stream = Open(Music);
        stream.Start();
        stream.Poll();
        _native.CreateFailure = _ => new InvalidOperationException("no tap today");
        Playing(7);
        _native.LastWatch!.Raise(MacWatchEvents.ProcessListChanged);
        stream.Poll();
        Assert.Empty(_native.Taps);
        Assert.Contains("no tap today", _events[^1].Message);

        _native.CreateFailure = null;
        _time.Advance(TimeSpan.FromSeconds(1));
        stream.Poll();
        Assert.Empty(_native.Taps); // not yet time to retry
        _time.Advance(TimeSpan.FromSeconds(2));
        stream.Poll();
        Assert.Single(_native.Taps);
    }

    [Fact]
    public void The_os_refusing_the_tap_surfaces_its_sentence()
    {
        Playing(7);
        _native.CreateFailure = _ => new InvalidOperationException("AudioHardwareCreateProcessTap failed: 'nope'");
        var ex = Assert.Throws<InvalidOperationException>(() => Open(Music));
        Assert.Contains("nope", ex.Message);
    }

    // ------------------------------------------------------------------------------- reading and stopping

    [Fact]
    public void Read_returns_what_the_tap_holds_and_stopping_keeps_it_readable_while_releasing_the_mute()
    {
        Playing(7);
        using var stream = Open(Music);
        stream.Start();
        var tap = _native.Last!;
        Assert.True(tap.Started);
        tap.Push(0.1f, 0.2f, 0.3f, 0.4f, 0.5f, 0.6f);

        var first = new float[2];
        Assert.Equal(2, stream.Read(first));
        Assert.Equal([0.1f, 0.2f], first);

        stream.Stop();
        Assert.True(tap.Stopped);
        Assert.True(tap.Disposed); // destroying the tap is what releases the mute

        var rest = new float[8];
        Assert.Equal(4, stream.Read(rest));
        Assert.Equal([0.3f, 0.4f, 0.5f, 0.6f], rest[..4]);
        Assert.Equal(0, stream.Read(rest));
    }

    [Fact]
    public void Stop_twice_and_dispose_after_stop_are_harmless_and_release_once()
    {
        Playing(7);
        var stream = Open(Music);
        stream.Start();
        stream.Stop();
        stream.Stop();
        stream.Dispose();
        Assert.Single(_native.Taps);
        Assert.True(_native.Last!.Disposed);
    }

    [Fact]
    public void A_start_the_os_refuses_throws_with_its_sentence_and_the_tap_is_released_on_dispose()
    {
        Playing(7);
        var stream = Open(Music);
        _native.Last!.StartFailure = new InvalidOperationException("AudioDeviceStart failed: 'who?'");
        var ex = Assert.Throws<InvalidOperationException>(() => stream.Start());
        Assert.Contains("who?", ex.Message);
        stream.Dispose();
        Assert.True(_native.Last.Disposed);
    }

    // ------------------------------------------------------------------------ following the app

    [Fact]
    public void A_new_helper_process_joins_the_tap_without_a_rebuild()
    {
        Playing(7);
        using var stream = Open(Music);
        stream.Start();
        var tap = _native.Last!;

        _native.Add(20, 777, Music.Id, "Music Player Helper");
        tap.Raise(MacTapEvent.ProcessListChanged);
        stream.Poll();

        Assert.Equal([7u, 20u], tap.Processes);
        Assert.Equal(1, tap.SetProcessesCalls);
        Assert.Single(_native.Taps);
        Assert.Empty(_events);
    }

    [Fact]
    public void Other_users_processes_and_this_apps_own_are_never_tapped()
    {
        Playing(7);
        _native.Add(21, 888, Music.Id, "Someone else's", owned: false);
        _native.Add(22, Own, Music.Id, "Ourselves");
        using var stream = Open(Music);
        Assert.Equal([7u], _native.Last!.Processes);
    }

    [Fact]
    public void An_app_that_quits_is_reported_once_and_followed_when_it_plays_again()
    {
        Playing(7);
        using var stream = Open(Music);
        stream.Start();
        var tap = _native.Last!;

        _native.Processes.Clear();
        tap.Raise(MacTapEvent.ProcessListChanged);
        stream.Poll();
        tap.Raise(MacTapEvent.ProcessListChanged);
        stream.Poll();
        var quit = Assert.Single(_events);
        Assert.Equal(CaptureEventKind.SourceQuit, quit.Kind);
        Assert.Contains("Music Player quit", quit.Message);

        _native.Add(31, 901, Music.Id, "Music Player"); // restarted under a new pid
        tap.Raise(MacTapEvent.ProcessListChanged);
        stream.Poll();

        Assert.Equal([31u], tap.Processes);
        Assert.Equal(2, _events.Count);
        Assert.Equal(CaptureEventKind.FormatChanged, _events[1].Kind);
        Assert.Contains("playing again", _events[1].Message);
        Assert.Single(_native.Taps);
    }

    // ------------------------------------------------------------------------------- device changes

    [Fact]
    public void An_output_device_change_rebuilds_the_tap_after_the_events_settle_and_carries_on()
    {
        Playing(7);
        using var stream = Open(Music);
        stream.Start();
        var first = _native.Last!;
        first.Push(0.5f, 0.5f, 0.25f, 0.25f); // audio still in the old ring

        _native.OutputName = "Headphones";
        first.Raise(MacTapEvent.DefaultOutputChanged);
        first.Raise(MacTapEvent.RateChanged);
        stream.Poll();
        Assert.Single(_native.Taps); // not yet: one change raises several events

        _time.Advance(TimeSpan.FromMilliseconds(350));
        stream.Poll();

        Assert.Equal(2, _native.Taps.Count);
        var second = _native.Last!;
        Assert.NotSame(first, second);
        Assert.True(second.Started);
        Assert.True(first.Disposed);
        Assert.Equal([7u], second.Processes);
        var e = Assert.Single(_events);
        Assert.Equal(CaptureEventKind.DeviceChanged, e.Kind);
        Assert.Equal("The output device changed to Headphones; the capture carries on.", e.Message);

        second.Push(0.75f, 0.75f);
        var all = new float[16];
        Assert.Equal(6, stream.Read(all));
        Assert.Equal([0.5f, 0.5f, 0.25f, 0.25f, 0.75f, 0.75f], all[..6]); // the old ring's audio comes first, nothing is lost
    }

    [Fact]
    public void A_rebuilt_tap_at_another_rate_is_converted_to_the_rate_the_session_started_with()
    {
        Playing(7);
        using var stream = Open(Music);
        stream.Start();
        var first = _native.Last!;
        _native.NextTapRate = 24000; // the new device runs at half the rate
        first.Raise(MacTapEvent.DefaultOutputChanged);
        stream.Poll();
        _time.Advance(TimeSpan.FromMilliseconds(350));
        stream.Poll();

        Assert.Equal(new AudioFormat(48000, 2), stream.Format); // the session cannot be told, so the format never changes
        var second = _native.Last!;
        var ramp = new float[200];
        for (int i = 0; i < 100; i++) ramp[i * 2] = ramp[i * 2 + 1] = i / 100f;
        second.Push(ramp);

        var output = new float[1000];
        int got = stream.Read(output);
        Assert.InRange(got / 2, 190, 200); // 100 frames at 24 kHz are about 200 at 48 kHz
        for (int i = 4; i < got / 2; i++) Assert.True(output[i * 2] >= output[(i - 1) * 2] - 1e-6f, "the ramp stays monotonic");
    }

    [Fact]
    public void A_format_change_alone_rebuilds_with_a_format_sentence()
    {
        Playing(7);
        using var stream = Open(Music);
        stream.Start();
        _native.Last!.Raise(MacTapEvent.TapFormatChanged);
        stream.Poll();
        _time.Advance(TimeSpan.FromMilliseconds(350));
        stream.Poll();
        Assert.Equal(CaptureEventKind.FormatChanged, Assert.Single(_events).Kind);
    }

    [Fact]
    public void A_rebuild_the_os_refuses_is_reported_once_and_tried_again_later()
    {
        Playing(7);
        using var stream = Open(Music);
        stream.Start();
        var first = _native.Last!;
        first.Raise(MacTapEvent.DefaultOutputChanged);
        stream.Poll();
        _native.CreateFailure = _ => new InvalidOperationException("no device");
        _time.Advance(TimeSpan.FromMilliseconds(350));
        stream.Poll();
        Assert.False(first.Disposed); // the old tap keeps running until a new one exists
        Assert.Equal(CaptureEventKind.SilenceSuspected, Assert.Single(_events).Kind);

        _time.Advance(TimeSpan.FromSeconds(1));
        stream.Poll();
        Assert.Single(_events); // not yet time to retry

        _native.CreateFailure = null;
        _time.Advance(TimeSpan.FromSeconds(2));
        stream.Poll();
        Assert.True(first.Disposed);
        Assert.Equal(CaptureEventKind.DeviceChanged, _events[^1].Kind);
    }

    // ----------------------------------------------------------------- permission and silence

    [Fact]
    public void A_start_still_waiting_on_the_permission_prompt_returns_and_says_so_once()
    {
        Playing(7);
        using var stream = Open(Music, options: Blocked());
        var gate = new ManualResetEventSlim(false);
        _native.Last!.StartGate = gate;

        stream.Start(); // returns after StartWait although the OS call is blocked
        Assert.False(_native.Last.Started);
        _time.Advance(TimeSpan.FromSeconds(3));
        stream.Poll();
        stream.Poll();
        var e = Assert.Single(_events);
        Assert.Equal(CaptureEventKind.SilenceSuspected, e.Kind);
        Assert.StartsWith("Waiting for permission", e.Message);

        gate.Set(); // the user clicked Allow
        SpinWait.SpinUntil(() => _native.Last.Started, TimeSpan.FromSeconds(5));
        Assert.True(_native.Last.Started);
    }

    [Fact]
    public void Stopping_while_the_permission_prompt_is_up_destroys_the_tap_and_lets_the_start_finish()
    {
        Playing(7);
        var stream = Open(Music, options: Blocked());
        var gate = new ManualResetEventSlim(false);
        _native.Last!.StartGate = gate;
        stream.Start();

        stream.Dispose();
        Assert.True(_native.Last.Disposed);
        gate.Set();
    }

    [Fact]
    public void No_callbacks_at_all_after_the_start_returned_is_reported_once_and_cleared_when_audio_arrives()
    {
        Playing(7);
        using var stream = Open(Music);
        stream.Start();
        var tap = _native.Last!;

        _time.Advance(TimeSpan.FromSeconds(1));
        stream.Poll();
        Assert.Empty(_events);

        _time.Advance(TimeSpan.FromSeconds(2));
        stream.Poll();
        stream.Poll();
        var e = Assert.Single(_events);
        Assert.Equal(CaptureEventKind.SilenceSuspected, e.Kind);
        Assert.Contains("permission", e.Message);

        tap.CurrentStats = Stats(10, 5_000_000_000, 5_000_000_000);
        stream.Poll();
        Assert.Equal(2, _events.Count);
        Assert.Equal(CaptureEventKind.FormatChanged, _events[1].Kind);
    }

    [Fact]
    public void Exact_silence_from_an_app_that_reports_output_is_reported_once_and_cleared_when_sound_returns()
    {
        Playing(7);
        using var stream = Open(Music);
        stream.Start();
        var tap = _native.Last!;
        _time.Advance(TimeSpan.FromSeconds(1));

        tap.CurrentStats = Stats(100, 2_000_000_000, 1_000_000_000); // silent for 1 s: nothing yet
        stream.Poll();
        Assert.Empty(_events);

        tap.CurrentStats = Stats(300, 5_000_000_000, 1_000_000_000); // silent for 4 s, the app says it is playing
        stream.Poll();
        stream.Poll();
        var e = Assert.Single(_events);
        Assert.Equal(CaptureEventKind.SilenceSuspected, e.Kind);
        Assert.Contains("Music Player", e.Message);

        tap.CurrentStats = Stats(310, 5_100_000_000, 5_100_000_000);
        stream.Poll();
        Assert.Equal("Audio is arriving again.", _events[^1].Message);
        Assert.Equal(2, _events.Count);
    }

    [Fact]
    public void Silence_from_an_app_that_has_stopped_playing_is_not_worth_a_sentence()
    {
        Playing(7);
        using var stream = Open(Music);
        stream.Start();
        _native.Processes[0].Output = false; // paused
        _time.Advance(TimeSpan.FromSeconds(1));
        _native.Last!.CurrentStats = Stats(300, 9_000_000_000, 1_000_000_000);
        stream.Poll();
        Assert.Empty(_events);
    }

    [Fact]
    public void A_quiet_system_is_given_longer_before_it_is_called_silence()
    {
        _native.Self = 55;
        using var stream = Open(System);
        stream.Start();
        _time.Advance(TimeSpan.FromSeconds(1));
        _native.Last!.CurrentStats = Stats(300, 7_000_000_000, 1_000_000_000); // 6 s
        stream.Poll();
        Assert.Empty(_events);
        _native.Last.CurrentStats = Stats(600, 12_000_000_000, 1_000_000_000); // 11 s
        stream.Poll();
        Assert.Equal(CaptureEventKind.SilenceSuspected, Assert.Single(_events).Kind);
    }

    [Fact]
    public void The_monitor_thread_polls_and_stops_with_the_stream()
    {
        Playing(7);
        var stream = Open(Music, options: Options(monitor: true) with { PollEvery = TimeSpan.FromMilliseconds(10) });
        stream.Start();
        var tap = _native.Last!;
        _native.Add(20, 777, Music.Id, "Helper");
        tap.Raise(MacTapEvent.ProcessListChanged);
        Assert.True(SpinWait.SpinUntil(() => tap.Processes.Count == 2, TimeSpan.FromSeconds(5)));
        stream.Dispose();
    }
}
