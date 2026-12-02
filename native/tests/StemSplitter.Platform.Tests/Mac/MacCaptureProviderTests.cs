#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Platform;
using StemSplitter.Platform.Linux;
using StemSplitter.Platform.Mac;
using StemSplitter.Platform.Windows;

namespace StemSplitter.Platform.Tests;

/// <summary>
/// The capture providers until the macOS shim exists: macOS lists input devices from the audio engine and says in one
/// sentence that capture is not built yet; Windows and Linux are stubs whose reason says what a port needs. None of them
/// opens anything, so none can raise a permission prompt.
/// </summary>
public class CaptureProviderStubTests
{
    private static readonly CaptureKind[] Kinds = [CaptureKind.App, CaptureKind.System, CaptureKind.InputDevice];

    [Fact]
    public async Task The_macOS_placeholder_lists_input_devices_and_answers_every_kind_with_a_reason()
    {
        var audio = new FakeAudioEngine(new ManualClock());
        var provider = new MacCaptureProvider(audio);

        var targets = await provider.ListTargetsAsync();
        Assert.NotEmpty(targets);
        Assert.All(targets, t => Assert.Equal(CaptureKind.InputDevice, t.Kind));
        Assert.Equal(audio.Devices(DeviceKind.Input).Select(d => (d.Id, d.Name)), targets.Select(t => (t.Id, t.DisplayName)));

        Assert.Equal(Capability.No(MacCaptureProvider.NotBuiltReason), provider.Supports(CaptureKind.App));
        Assert.Equal(Capability.No(MacCaptureProvider.NotBuiltReason), provider.Supports(CaptureKind.System));
        Assert.False(provider.Supports(CaptureKind.InputDevice).Supported);
        foreach (var kind in Kinds) Assert.Equal(PermissionState.Unsupported, await provider.CheckPermissionAsync(kind));
        Assert.Null(audio.OpenConfig); // listing the devices opened nothing
    }

    [Fact]
    public void The_macOS_placeholder_opens_nothing_and_says_why()
    {
        var provider = new MacCaptureProvider(new FakeAudioEngine(new ManualClock()));
        var ex = Assert.Throws<NotSupportedException>(() => provider.Open(new CaptureTarget(CaptureKind.App, "x", "x"), new CaptureOptions()));
        Assert.Equal(MacCaptureProvider.NotBuiltReason, ex.Message);
    }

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
