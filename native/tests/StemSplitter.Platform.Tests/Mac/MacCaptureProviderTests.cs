#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Live;
using StemSplitter.Core.Platform;
using StemSplitter.Platform.Linux;
using StemSplitter.Platform.Mac;
using StemSplitter.Platform.Mac.Capture;
using StemSplitter.Platform.Windows;

namespace StemSplitter.Platform.Tests;

/// <summary>
/// The macOS capture provider over a fake shim and the fake audio engine: what it lists, what it supports, which
/// permission it reports for which kind, and which stream it opens. None of it creates a tap or asks for a permission.
/// </summary>
public class MacCaptureProviderTests
{
    private readonly FakeMacNative _native = new() { Self = 5 };
    private readonly FakeAudioEngine _audio = new(new ManualClock());

    private MacCaptureProvider Provider(IPermissions? permissions = null) =>
        new(_audio, permissions ?? new FixedPermissions(PermissionState.Granted), _native, new MacStreamOptions { RunMonitor = false, OwnPid = 4242 });

    [Fact]
    public async Task Targets_are_the_audible_apps_then_System_then_the_input_devices()
    {
        _native.Add(1, 100, "com.example.music", "Music Player");
        _native.Add(2, 101, "com.example.paused", "Paused App", output: false);
        _native.Add(3, 4242, "net.iadev.stem-splitter", "Stem Splitter");

        var targets = await Provider().ListTargetsAsync();

        Assert.Equal(
        [
            new CaptureTarget(CaptureKind.App, "com.example.music", "Music Player"),
            new CaptureTarget(CaptureKind.System, MacCaptureProvider.SystemId, "System"),
            .. _audio.Devices(DeviceKind.Input).Select(d => new CaptureTarget(CaptureKind.InputDevice, d.Id, d.Name)),
        ], targets);
        Assert.Null(_audio.OpenConfig); // listing the devices opened nothing
        Assert.Empty(_native.Taps);
    }

    [Fact]
    public async Task Without_the_capture_library_only_input_devices_are_listed_and_apps_and_system_say_why()
    {
        _native.Availability = Capability.No("The capture library is not built. Run native/shim/stemcapture-mac/build.sh.");
        var provider = Provider();

        var targets = await provider.ListTargetsAsync();
        Assert.NotEmpty(targets);
        Assert.All(targets, t => Assert.Equal(CaptureKind.InputDevice, t.Kind));
        Assert.Equal(_native.Availability, provider.Supports(CaptureKind.App));
        Assert.Equal(_native.Availability, provider.Supports(CaptureKind.System));
        Assert.True(provider.Supports(CaptureKind.InputDevice).Supported);
        var ex = Assert.Throws<NotSupportedException>(() => provider.Open(new CaptureTarget(CaptureKind.System, "system", "System"), new CaptureOptions()));
        Assert.Contains("not built", ex.Message);
    }

    [Fact]
    public void Supports_is_the_shim_for_apps_and_system_and_the_audio_engine_for_inputs()
    {
        var provider = Provider();
        Assert.True(provider.Supports(CaptureKind.App).Supported);
        Assert.True(provider.Supports(CaptureKind.System).Supported);
        Assert.Equal(_audio.Monitoring, provider.Supports(CaptureKind.InputDevice));
    }

    [Fact]
    public async Task Permission_checks_ask_the_right_permission_for_each_kind()
    {
        var permissions = new FixedPermissions(PermissionState.NotDetermined);
        var provider = Provider(permissions);
        Assert.Equal(PermissionState.NotDetermined, await provider.CheckPermissionAsync(CaptureKind.App));
        await provider.CheckPermissionAsync(CaptureKind.System);
        await provider.CheckPermissionAsync(CaptureKind.InputDevice);
        Assert.Equal([PermissionKind.SystemAudio, PermissionKind.SystemAudio, PermissionKind.Microphone], permissions.Checked);
        Assert.Empty(permissions.Requested); // a check never prompts
    }

    [Fact]
    public void Open_makes_a_tap_stream_for_an_app_and_the_system_and_an_engine_stream_for_an_input()
    {
        _native.Add(1, 100, "com.example.music", "Music Player");
        var provider = Provider();

        using var app = provider.Open(new CaptureTarget(CaptureKind.App, "com.example.music", "Music Player"), new CaptureOptions());
        using var system = provider.Open(new CaptureTarget(CaptureKind.System, "system", "System"), new CaptureOptions(MuteSource: false));
        using var input = provider.Open(new CaptureTarget(CaptureKind.InputDevice, "fake-in", "Fake Input"), new CaptureOptions());

        Assert.IsType<MacTapCaptureStream>(app);
        Assert.IsType<MacTapCaptureStream>(system);
        Assert.IsType<EngineInputCaptureStream>(input);
        Assert.Equal(2, _native.Taps.Count);
        Assert.True(_native.Taps[0].Mute);
        Assert.False(_native.Taps[1].Mute);
        Assert.Equal(new AudioFormat(44100, 2), input.Format);
    }

    [Fact]
    public void Leftover_taps_are_reaped_on_request_and_never_throw()
    {
        _native.Reaped = 2;
        var provider = Provider();
        Assert.Equal(2, provider.ReapLeftovers());
        Assert.Equal(1, _native.ReapCalls);
        Assert.IsAssignableFrom<ICaptureCleanup>(provider);
    }

    private sealed class FixedPermissions(PermissionState state) : IPermissions
    {
        public List<PermissionKind> Checked { get; } = new();
        public List<PermissionKind> Requested { get; } = new();
        public Capability Supports(PermissionKind kind) => Capability.Yes;
        public Task<PermissionState> CheckAsync(PermissionKind kind) { Checked.Add(kind); return Task.FromResult(state); }
        public Task<PermissionState> RequestAsync(PermissionKind kind) { Requested.Add(kind); return Task.FromResult(state); }
    }
}

/// <summary>Windows and Linux stay stubs whose reason says what a port needs.</summary>
public class CaptureProviderStubTests
{
    private static readonly CaptureKind[] Kinds = [CaptureKind.App, CaptureKind.System, CaptureKind.InputDevice];

    [Fact]
    public async Task Windows_and_Linux_say_what_a_port_needs_and_list_nothing()
    {
        foreach (var (provider, expected) in new (ICaptureProvider, string)[]
                 {
                     (new WindowsCaptureProvider(), "per-process loopback"),
                     (new LinuxCaptureProvider(), "PipeWire"),
                 })
        {
            foreach (var kind in Kinds)
            {
                var support = provider.Supports(kind);
                Assert.False(support.Supported);
                Assert.Contains(expected, support.Reason);
                Assert.Equal(PermissionState.Unsupported, await provider.CheckPermissionAsync(kind));
            }
            Assert.Empty(await provider.ListTargetsAsync());
            Assert.Throws<NotSupportedException>(() => provider.Open(new CaptureTarget(CaptureKind.System, "system", "System"), new CaptureOptions()));
        }
    }
}
