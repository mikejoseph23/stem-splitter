#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Platform;
using StemSplitter.Platform.Mac;

namespace StemSplitter.Platform.Tests;

/// <summary>
/// The macOS permissions over a fake shim. The system-audio request is decided by what a throwaway tap does after the
/// start call, which is the only signal macOS gives; here the fake tap plays each outcome.
/// </summary>
public class MacPermissionsTests
{
    private readonly FakeMacNative _native = new() { Self = 5 };

    private MacPermissions Permissions() => new(_native, promptTimeout: TimeSpan.FromSeconds(3), settle: TimeSpan.FromMilliseconds(200));

    [Theory]
    [InlineData(PermissionState.Granted)]
    [InlineData(PermissionState.Denied)]
    [InlineData(PermissionState.NotDetermined)]
    [InlineData(PermissionState.Unknown)]
    public async Task Check_reports_what_the_os_says_for_both_permissions_without_creating_a_tap(PermissionState os)
    {
        _native.SystemAudio = os;
        _native.Microphone = os;
        var permissions = Permissions();
        Assert.Equal(os, await permissions.CheckAsync(PermissionKind.SystemAudio));
        Assert.Equal(os, await permissions.CheckAsync(PermissionKind.Microphone));
        Assert.Empty(_native.Taps);
    }

    [Fact]
    public async Task Without_the_capture_library_everything_is_unsupported_with_its_reason()
    {
        _native.Availability = Capability.No("The capture library is not built.");
        var permissions = Permissions();
        Assert.Equal(Capability.No("The capture library is not built."), permissions.Supports(PermissionKind.SystemAudio));
        Assert.Equal(PermissionState.Unsupported, await permissions.CheckAsync(PermissionKind.Microphone));
        Assert.Equal(PermissionState.Unsupported, await permissions.RequestAsync(PermissionKind.SystemAudio));
    }

    [Fact]
    public async Task Requesting_what_is_already_decided_does_not_prompt()
    {
        _native.SystemAudio = PermissionState.Granted;
        _native.Microphone = PermissionState.Denied;
        var permissions = Permissions();
        Assert.Equal(PermissionState.Granted, await permissions.RequestAsync(PermissionKind.SystemAudio));
        Assert.Equal(PermissionState.Denied, await permissions.RequestAsync(PermissionKind.Microphone));
        Assert.Empty(_native.Taps);
    }

    [Fact]
    public async Task The_microphone_request_asks_the_os_and_returns_its_answer()
    {
        _native.Microphone = PermissionState.NotDetermined;
        _native.MicrophoneAfterRequest = PermissionState.Granted;
        Assert.Equal(PermissionState.Granted, await Permissions().RequestAsync(PermissionKind.Microphone));
    }

    [Fact]
    public async Task A_system_audio_request_that_gets_callbacks_is_granted_and_remembered_for_the_run()
    {
        _native.SystemAudio = PermissionState.NotDetermined;
        _native.OnStart = tap => tap.CurrentStats = new MacTapStatsBuilder().WithCallbacks(3);
        var permissions = Permissions();

        Assert.Equal(PermissionState.Granted, await permissions.RequestAsync(PermissionKind.SystemAudio));
        var tap = Assert.Single(_native.Taps);
        Assert.True(tap.Global);
        Assert.False(tap.Mute);              // asking silences nothing
        Assert.Equal([5u], tap.Processes);   // and never taps this app's own sound
        Assert.True(tap.Disposed);

        // the OS keeps answering "not determined" in this process until it restarts; the grant seen here is remembered
        Assert.Equal(PermissionState.Granted, await permissions.CheckAsync(PermissionKind.SystemAudio));
    }

    [Fact]
    public async Task A_start_that_returns_and_delivers_nothing_means_the_permission_was_refused()
    {
        _native.SystemAudio = PermissionState.NotDetermined;
        Assert.Equal(PermissionState.Denied, await Permissions().RequestAsync(PermissionKind.SystemAudio));
        Assert.True(_native.Last!.Disposed);
    }

    [Fact]
    public async Task A_prompt_nobody_answers_leaves_the_permission_undetermined_and_destroys_the_tap()
    {
        _native.SystemAudio = PermissionState.NotDetermined;
        var gate = new ManualResetEventSlim(false);
        _native.OnStart = tap => tap.StartGate = gate;
        var permissions = new MacPermissions(_native, promptTimeout: TimeSpan.FromMilliseconds(300), settle: TimeSpan.FromMilliseconds(100));

        Assert.Equal(PermissionState.NotDetermined, await permissions.RequestAsync(PermissionKind.SystemAudio));
        Assert.True(_native.Last!.Disposed);
        gate.Set();
    }

    [Fact]
    public async Task A_tap_the_os_will_not_create_leaves_the_state_unknown()
    {
        _native.SystemAudio = PermissionState.NotDetermined;
        _native.CreateFailure = _ => new InvalidOperationException("no");
        Assert.Equal(PermissionState.Unknown, await Permissions().RequestAsync(PermissionKind.SystemAudio));
    }
}

/// <summary>Makes a stats record for the fakes without spelling every field.</summary>
internal sealed class MacTapStatsBuilder
{
    public ulong Callbacks { get; private set; }

    public MacTapStatsBuilder WithCallbacks(ulong n)
    {
        Callbacks = n;
        return this;
    }

    public static implicit operator StemSplitter.Platform.Mac.Capture.MacTapStats(MacTapStatsBuilder b) =>
        new(b.Callbacks, 0, b.Callbacks * 512, 0, 1, 1, 1, 0.1f, true);
}
