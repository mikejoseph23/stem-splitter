#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Platform;
using StemSplitter.Platform.Capture;
using StemSplitter.Platform.Windows;
using StemSplitter.Platform.Windows.Capture;

namespace StemSplitter.Platform.Tests.Windows;

/// <summary>Grouping Windows' audio sessions into the apps a user sees.</summary>
public class WindowsAppGroupsTests
{
    private const uint Own = 4242;
    private readonly FakeWindowsNative _native = new();

    [Fact]
    public void A_browser_playing_from_a_child_process_is_one_app_rooted_at_the_browser()
    {
        _native.Add(10, 1, "explorer.exe");
        _native.Add(100, 10, "chrome.exe");                 // the browser
        _native.Add(101, 100, "chrome.exe", playing: true); // its audio service
        _native.Add(102, 100, "chrome.exe", playing: false);

        var app = Assert.Single(WindowsAppGroups.Group(_native, (int)Own));
        Assert.Equal(@"c:\apps\chrome.exe", app.AppId);
        Assert.Equal("Google Chrome", app.Name);
        Assert.True(app.Playing);
        Assert.Equal(100u, app.Root);
        Assert.Equal([101u, 102u], app.SessionPids);
    }

    [Fact]
    public void Our_own_tree_the_system_sounds_and_shared_sessions_are_never_apps()
    {
        _native.Add(Own, 1, "Stem Splitter.exe", playing: true);
        _native.Add(50, 1, "music.exe", playing: true);
        _native.Sessions.Add(new WinSession(0, true, true, 0.1f));   // system sounds
        _native.Sessions.Add(new WinSession(77, true, false, 0.1f)); // a process that already exited

        var app = Assert.Single(WindowsAppGroups.Audible(_native, (int)Own));
        Assert.Equal("music", app.Name);
    }

    [Fact]
    public void Only_playing_apps_are_audible_and_they_are_listed_by_name()
    {
        _native.Add(30, 1, "zebra.exe", playing: true);
        _native.Add(31, 1, "alpha.exe", playing: true);
        _native.Add(32, 1, "paused.exe", playing: false);

        var names = WindowsAppGroups.Audible(_native, (int)Own).Select(a => a.Name);
        Assert.Equal(["alpha", "zebra"], names);
        Assert.NotNull(WindowsAppGroups.Find(_native, (int)Own, @"c:\apps\paused.exe"));
    }

    [Fact]
    public void A_parent_chain_that_loops_through_reused_ids_still_ends()
    {
        _native.Add(1, 2, "a.exe", playing: true);
        _native.Add(2, 1, "a.exe");
        var app = Assert.Single(WindowsAppGroups.Group(_native, (int)Own));
        Assert.True(app.Root is 1 or 2);
    }
}

/// <summary>Turning the captured app down and back, including after a crash.</summary>
public class SessionDuckerTests : IDisposable
{
    private readonly FakeWindowsNative _native = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("stem-ducker-").FullName;
    private string Ledger => Path.Combine(_dir, WindowsCaptureProvider.LedgerFileName);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void It_records_the_level_before_turning_down_and_puts_it_back()
    {
        _native.Add(20, 1, "music.exe", playing: true, volume: 0.8f);
        var ducker = new SessionDucker(_native, Ledger);

        Assert.True(ducker.Ensure([20]));
        Assert.Equal(SessionDucker.Level, _native.Volumes[20]);
        Assert.Equal(0.8f, SessionDucker.ReadLedger(Ledger)[@"c:\apps\music.exe"]);
        Assert.False(ducker.Ensure([20])); // already down: nothing changes

        ducker.RestoreAll();
        Assert.Equal(0.8f, _native.Volumes[20]);
        Assert.False(File.Exists(Ledger));
    }

    [Fact]
    public void A_level_moved_during_the_capture_is_turned_down_again_and_the_first_level_is_the_one_restored()
    {
        _native.Add(20, 1, "music.exe", playing: true, volume: 0.6f);
        var ducker = new SessionDucker(_native, Ledger);
        ducker.Ensure([20]);
        _native.Volumes[20] = 1f; // the user dragged the Volume Mixer slider

        Assert.True(ducker.Ensure([20]));
        Assert.Equal(SessionDucker.Level, _native.Volumes[20]);
        ducker.RestoreAll();
        Assert.Equal(0.6f, _native.Volumes[20]);
    }

    [Fact]
    public void After_a_crash_the_next_start_puts_the_level_back_and_an_app_not_running_waits_for_next_time()
    {
        _native.Add(20, 1, "music.exe", playing: true, volume: 0.9f);
        new SessionDucker(_native, Ledger).Ensure([20]); // and the app crashes without RestoreAll
        File.WriteAllText(Ledger, File.ReadAllText(Ledger).Replace("}", ",\"c:\\\\apps\\\\gone.exe\":0.5}"));

        Assert.Equal(1, SessionDucker.RestoreLeftovers(_native, Ledger));
        Assert.Equal(0.9f, _native.Volumes[20]);
        var left = SessionDucker.ReadLedger(Ledger);
        Assert.Equal([@"c:\apps\gone.exe"], left.Keys);
    }

    [Fact]
    public void A_level_the_user_changed_since_the_crash_is_left_alone()
    {
        _native.Add(20, 1, "music.exe", playing: true, volume: 0.9f);
        new SessionDucker(_native, Ledger).Ensure([20]);
        _native.Volumes[20] = 0.3f;

        Assert.Equal(0, SessionDucker.RestoreLeftovers(_native, Ledger));
        Assert.Equal(0.3f, _native.Volumes[20]);
        Assert.False(File.Exists(Ledger));
    }
}

/// <summary>The loopback stream over the fake: following the app, turning it down, reopening, and the sentences.</summary>
public class WindowsLoopbackStreamTests : IDisposable
{
    private const int Own = 4242;
    private readonly FakeWindowsNative _native = new();
    private readonly ManualTime _time = new();
    private readonly List<CaptureEvent> _events = [];
    private readonly string _dir = Directory.CreateTempSubdirectory("stem-loopback-").FullName;
    private readonly WinStreamOptions _options = new() { RunMonitor = false, OwnPid = Own, AppCheckEvery = TimeSpan.Zero };

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static readonly CaptureTarget Music = new(CaptureKind.App, @"c:\apps\music.exe", "Music");

    private WindowsLoopbackStream Open(CaptureTarget target, bool mute = true)
    {
        var ducker = new SessionDucker(_native, Path.Combine(_dir, WindowsCaptureProvider.LedgerFileName));
        var s = new WindowsLoopbackStream(_native, target, new CaptureOptions(mute), _options, ducker, _time);
        s.Changed += _events.Add;
        return s;
    }

    [Fact]
    public void An_app_is_captured_from_its_root_and_turned_down_with_the_gain_raised_to_match()
    {
        _native.Add(30, 1, "music.exe");
        _native.Add(31, 30, "music.exe", playing: true, volume: 0.7f);
        using var s = Open(Music);
        s.Start();

        var loop = Assert.Single(_native.Opened);
        Assert.Equal(30u, loop.Pid);
        Assert.False(loop.Exclude);
        Assert.True(loop.Started);
        Assert.Equal(SessionDucker.Level, _native.Volumes[31]);
        Assert.Equal(1f / SessionDucker.Level, loop.Gain, 3);

        s.Stop();
        Assert.Equal(0.7f, _native.Volumes[31]);
    }

    [Fact]
    public void Without_mute_the_app_keeps_its_level()
    {
        _native.Add(30, 1, "music.exe", playing: true, volume: 0.7f);
        using var s = Open(Music, mute: false);
        s.Start();
        Assert.Equal(0.7f, _native.Volumes[30]);
        Assert.Equal(1f, _native.Opened[0].Gain);
    }

    [Fact]
    public void The_system_excludes_our_own_tree_is_never_turned_down_and_says_the_original_keeps_playing()
    {
        _native.Add(30, 1, "music.exe", playing: true, volume: 0.7f);
        using var s = Open(new CaptureTarget(CaptureKind.System, WindowsCaptureProvider.SystemId, "System"));
        s.Start();

        var loop = Assert.Single(_native.Opened);
        Assert.Equal((uint)Own, loop.Pid);
        Assert.True(loop.Exclude);
        Assert.Equal(0.7f, _native.Volumes[30]);
        Assert.Contains(_events, e => e.Message!.Contains("keeps playing the original sound"));
    }

    [Fact]
    public void An_app_that_plays_nothing_cannot_be_opened()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Open(Music));
        Assert.Contains("not playing", ex.Message);
    }

    [Fact]
    public void When_the_app_quits_the_capture_says_so_and_follows_it_when_it_plays_again()
    {
        _native.Add(30, 1, "music.exe", playing: true);
        using var s = Open(Music);
        s.Start();

        _native.Quit(30);
        s.Poll();
        Assert.Equal(CaptureEventKind.SourceQuit, _events[^1].Kind);
        Assert.Single(_native.Opened);

        _native.Add(40, 1, "music.exe", playing: true, volume: 0.5f);
        s.Poll();
        Assert.Equal(2, _native.Opened.Count);
        Assert.Equal(40u, _native.Opened[1].Pid);
        Assert.True(_native.Opened[1].Started);
        Assert.True(_native.Opened[0].Disposed);
        Assert.Equal(SessionDucker.Level, _native.Volumes[40]);
        Assert.Contains("playing again", _events[^1].Message);
    }

    [Fact]
    public void A_capture_Windows_stopped_is_opened_again_and_what_the_old_one_held_is_still_read()
    {
        _native.Add(30, 1, "music.exe", playing: true);
        using var s = Open(Music);
        s.Start();
        var first = _native.Opened[0];
        first.Ring.Enqueue(0.25f);
        first.Ring.Enqueue(-0.25f);
        first.PendingEvents = WinLoopbackEvents.Stopped;

        s.Poll();
        Assert.Equal(2, _native.Opened.Count);
        Assert.Equal(CaptureEventKind.DeviceChanged, _events[^1].Kind);
        _native.Opened[1].Ring.Enqueue(0.5f);
        _native.Opened[1].Ring.Enqueue(0.5f);

        var buffer = new float[8];
        Assert.Equal(4, s.Read(buffer));
        Assert.Equal([0.25f, -0.25f, 0.5f, 0.5f], buffer[..4]);
    }

    [Fact]
    public void Nothing_from_Windows_and_silence_while_the_app_plays_are_each_said_once_and_the_recovery_too()
    {
        _native.Add(30, 1, "music.exe", playing: true);
        using var s = Open(Music, mute: false);
        s.Start();
        var loop = _native.Opened[0];

        _time.Advance(TimeSpan.FromSeconds(3));
        s.Poll();
        s.Poll();
        Assert.Single(_events, e => e.Message!.Contains("No audio is arriving"));

        loop.CurrentStats = new WinLoopbackStats(10, 4410, 0, NowNs: 5_000_000_000, 5_000_000_000, LastNonzeroNs: 1_000_000_000, 10, 0, true);
        _time.Advance(TimeSpan.FromSeconds(1));
        s.Poll();
        s.Poll();
        Assert.Single(_events, e => e.Message!.Contains("Only silence is arriving from Music"));

        loop.CurrentStats = loop.CurrentStats with { LastNonzeroNs = 5_000_000_000 };
        s.Poll();
        Assert.Equal("Audio is arriving again.", _events[^1].Message);
    }

    [Fact]
    public void Silence_from_a_paused_app_is_not_a_problem()
    {
        _native.Add(30, 1, "music.exe", playing: true);
        using var s = Open(Music, mute: false);
        s.Start();
        _native.Sessions[0] = _native.Sessions[0] with { Active = false };
        _native.Opened[0].CurrentStats = new WinLoopbackStats(10, 4410, 0, 9_000_000_000, 9_000_000_000, 0, 10, 0, true);
        _time.Advance(TimeSpan.FromSeconds(5));
        s.Poll();
        Assert.DoesNotContain(_events, e => e.Kind == CaptureEventKind.SilenceSuspected);
    }
}

/// <summary>The provider over the fake: targets, support and the streams it opens.</summary>
public class WindowsCaptureProviderTests : IDisposable
{
    private readonly FakeWindowsNative _native = new();
    private readonly FakeAudioEngine _audio = new(new ManualClock());
    private readonly string _dir = Directory.CreateTempSubdirectory("stem-wincap-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private WindowsCaptureProvider Provider(IPermissions? permissions = null) =>
        new(_audio, permissions ?? new FixedPermissions(PermissionState.Granted), _native,
            new WinStreamOptions { RunMonitor = false, OwnPid = 4242 }, Path.Combine(_dir, WindowsCaptureProvider.LedgerFileName));

    [Fact]
    public async Task Targets_are_the_playing_apps_then_System_then_the_input_devices()
    {
        _native.Add(30, 1, "music.exe", playing: true);
        _native.Add(31, 1, "paused.exe", playing: false);

        var targets = await Provider().ListTargetsAsync();
        Assert.Equal(
        [
            new CaptureTarget(CaptureKind.App, @"c:\apps\music.exe", "music"),
            new CaptureTarget(CaptureKind.System, WindowsCaptureProvider.SystemId, "System"),
            .. _audio.Devices(DeviceKind.Input).Select(d => new CaptureTarget(CaptureKind.InputDevice, d.Id, d.Name)),
        ], targets);
        Assert.Empty(_native.Opened);
    }

    [Fact]
    public async Task Without_process_loopback_only_inputs_are_listed_and_apps_and_system_say_why()
    {
        _native.Availability = Capability.No("Capturing app or system audio needs Windows 10 version 2004 or later.");
        var provider = Provider();
        Assert.All(await provider.ListTargetsAsync(), t => Assert.Equal(CaptureKind.InputDevice, t.Kind));
        Assert.Equal(_native.Availability, provider.Supports(CaptureKind.App));
        var ex = Assert.Throws<NotSupportedException>(() => provider.Open(new CaptureTarget(CaptureKind.System, "system", "System"), new CaptureOptions()));
        Assert.Contains("2004", ex.Message);
    }

    [Fact]
    public async Task Inputs_open_through_the_audio_engine_and_report_the_microphone_permission()
    {
        var provider = Provider(new FixedPermissions(PermissionState.Denied));
        var input = _audio.Devices(DeviceKind.Input)[0];
        using var stream = provider.Open(new CaptureTarget(CaptureKind.InputDevice, input.Id, input.Name), new CaptureOptions());
        Assert.IsType<EngineInputCaptureStream>(stream);
        Assert.Equal(PermissionState.Denied, await provider.CheckPermissionAsync(CaptureKind.InputDevice));
    }

    [Fact]
    public void Only_an_app_is_silenced_so_a_system_capture_never_claims_it()
    {
        var provider = Provider();
        Assert.IsAssignableFrom<StemSplitter.Core.Live.ICaptureMuting>(provider);
        Assert.True(provider.SilencesSource(CaptureKind.App));
        Assert.False(provider.SilencesSource(CaptureKind.System));
        Assert.False(provider.SilencesSource(CaptureKind.InputDevice));
    }

    [Fact]
    public void Reaping_puts_back_a_level_a_crashed_run_left_down()
    {
        _native.Add(30, 1, "music.exe", playing: true, volume: 0.4f);
        new SessionDucker(_native, Path.Combine(_dir, WindowsCaptureProvider.LedgerFileName)).Ensure([30]);
        Assert.Equal(1, Provider().ReapLeftovers());
        Assert.Equal(0.4f, _native.Volumes[30]);
    }

    [Fact]
    public void The_real_library_says_what_is_missing_instead_of_throwing()
    {
        var real = new WindowsCaptureNative();
        if (!OperatingSystem.IsWindows()) Assert.False(real.Availability.Supported);
        if (!real.Availability.Supported) Assert.False(string.IsNullOrWhiteSpace(real.Availability.Reason));
    }
}

/// <summary>The microphone privacy switches as a capability.</summary>
public class WindowsPermissionsTests
{
    [Theory]
    [InlineData(true, true, true, null)]
    [InlineData(null, null, null, null)]
    [InlineData(false, true, true, "for this device")]
    [InlineData(true, false, true, "Turn on Microphone access")]
    [InlineData(true, true, false, "Let desktop apps access your microphone")]
    public async Task Each_switch_that_is_off_has_its_own_sentence(bool? device, bool? user, bool? desktop, string? expected)
    {
        var permissions = new WindowsPermissions(() => new MicrophonePrivacy(device, user, desktop));
        var access = permissions.MicrophoneAccess;
        if (expected is null)
        {
            Assert.True(access.Supported);
            Assert.Equal(PermissionState.Granted, await permissions.CheckAsync(PermissionKind.Microphone));
        }
        else
        {
            Assert.False(access.Supported);
            Assert.Contains(expected, access.Reason);
            Assert.Equal(PermissionState.Denied, await permissions.RequestAsync(PermissionKind.Microphone));
        }
        Assert.Equal(PermissionState.Granted, await permissions.CheckAsync(PermissionKind.SystemAudio));
    }
}

/// <summary>Where ffmpeg is looked for on Windows after the process PATH.</summary>
public class WindowsToolFoldersTests
{
    [Fact]
    public void The_saved_path_comes_first_then_winget_newest_version_first_then_the_usual_installers()
    {
        var local = "L";
        var packages = Path.Combine(local, "Microsoft", "WinGet", "Packages");
        var gyan = Path.Combine(packages, "Gyan.FFmpeg_Microsoft.Winget.Source_8wekyb3d8bbwe");
        var env = new Dictionary<string, string>
        {
            ["LOCALAPPDATA"] = local, ["USERPROFILE"] = "U", ["ProgramData"] = "D", ["ProgramFiles"] = "P", ["SystemDrive"] = "C:",
        };
        IEnumerable<string> Sub(string folder) =>
            folder == packages ? [gyan, Path.Combine(packages, "Other.Tool_x")]
            : folder == gyan ? [Path.Combine(gyan, "ffmpeg-7.1-full_build"), Path.Combine(gyan, "ffmpeg-8.0-full_build")]
            : [];

        var folders = WindowsToolFolders.Usual([@"C:\saved", @"c:\SAVED"], n => env.GetValueOrDefault(n), Sub);

        Assert.Equal(
        [
            @"C:\saved",
            Path.Combine(local, "Microsoft", "WinGet", "Links"),
            Path.Combine(gyan, "ffmpeg-8.0-full_build", "bin"),
            Path.Combine(gyan, "ffmpeg-7.1-full_build", "bin"),
            Path.Combine("U", "scoop", "shims"),
            Path.Combine("D", "chocolatey", "bin"),
            Path.Combine("P", "ffmpeg", "bin"),
            Path.Combine("C:" + Path.DirectorySeparatorChar, "ffmpeg", "bin"),
        ], folders);
    }
}

internal sealed class FixedPermissions(PermissionState state) : IPermissions
{
    public Capability Supports(PermissionKind kind) => Capability.Yes;
    public Task<PermissionState> CheckAsync(PermissionKind kind) => Task.FromResult(state);
    public Task<PermissionState> RequestAsync(PermissionKind kind) => Task.FromResult(state);
}
