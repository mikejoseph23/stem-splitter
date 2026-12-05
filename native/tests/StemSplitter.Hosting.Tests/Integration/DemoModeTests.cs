using StemSplitter.Core.Platform;

namespace StemSplitter.Hosting.Tests.Integration;

public class DemoModeTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("ssd").FullName;

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    [Fact]
    public async Task The_demo_swaps_in_a_silent_device_on_real_time_demo_sources_and_granted_permissions()
    {
        var options = HostOptions.ForTests(_temp) with { UseFakes = false, Demo = true, Platform = PlatformKind.MacOS };
        await using var host = StemSplitterHost.Create(options);

        Assert.IsType<FakeAudioEngine>(host.Get<IAudioEngine>());
        Assert.IsType<SystemClock>(host.Get<IClock>());
        Assert.Contains(host.Get<IAudioEngine>().Devices(DeviceKind.Input), d => d.Name == "Scarlett 2i2 USB");
        var capture = Assert.IsType<DemoCaptureProvider>(host.Get<ICaptureProvider>());
        Assert.Contains(await capture.ListTargetsAsync(), t => t is { Kind: CaptureKind.App, DisplayName: "Google Chrome" });
        Assert.Equal(PermissionState.Granted, await host.Get<IPermissions>().CheckAsync(PermissionKind.SystemAudio));
        Assert.IsType<StemSplitter.Platform.Mac.MacAppRelauncher>(host.Get<IAppRelauncher>());
        Assert.Null(host.Get<DemoSong>().Find()); // an empty library and no STEM_DEMO_AUDIO
    }

    [Fact]
    public void Only_STEM_DEMO_1_switches_the_demo_on()
    {
        var env = new Dictionary<string, string?> { ["STEM_DEMO_AUDIO"] = "/songs/a.m4a" };
        Assert.False(HostOptions.App.WithDemoFrom(n => env.GetValueOrDefault(n)).Demo);

        env["STEM_DEMO"] = "1";
        var demo = HostOptions.App.WithDemoFrom(n => env.GetValueOrDefault(n));
        Assert.True(demo.Demo);
        Assert.Equal("/songs/a.m4a", demo.DemoAudio);
        Assert.True(demo.AppUpdates);
    }
}
