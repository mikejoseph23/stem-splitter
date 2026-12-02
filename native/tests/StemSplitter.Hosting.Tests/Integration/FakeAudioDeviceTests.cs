using StemSplitter.Core.Platform;

namespace StemSplitter.Hosting.Tests.Integration;

public class FakeAudioDeviceTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("ssf").FullName;

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    [Fact]
    public async Task A_fake_audio_device_replaces_only_the_device_the_other_seams_stay_real()
    {
        var options = HostOptions.ForTests(_temp) with { UseFakes = false, FakeAudioDevice = true, Platform = PlatformKind.MacOS };
        await using var host = StemSplitterHost.Create(options);

        Assert.IsType<FakeAudioEngine>(host.Get<IAudioEngine>());
        Assert.Same(host.Get<IAudioEngine>(), host.Get<FakeAudioEngine>());
        Assert.IsType<SystemClock>(host.Get<IClock>()); // the host runs on real time; only the device has its own clock
        Assert.NotSame(host.Get<IClock>(), host.Get<ManualClock>());
        Assert.IsType<StemSplitter.Platform.Mac.MacCaptureProvider>(host.Get<ICaptureProvider>());
    }

    [Fact]
    public async Task Without_the_option_a_production_host_keeps_the_real_device()
    {
        var options = HostOptions.ForTests(_temp) with { UseFakes = false, Platform = PlatformKind.MacOS };
        await using var host = StemSplitterHost.Create(options);
        Assert.IsType<StemSplitter.Platform.Mac.MacAudioEngine>(host.Get<IAudioEngine>());
    }

    [Fact]
    public async Task The_option_means_nothing_when_everything_is_already_fake()
    {
        var options = HostOptions.ForTests(_temp) with { FakeAudioDevice = true };
        await using var host = StemSplitterHost.Create(options);
        Assert.Same(host.Get<IClock>(), host.Get<ManualClock>());
    }
}
