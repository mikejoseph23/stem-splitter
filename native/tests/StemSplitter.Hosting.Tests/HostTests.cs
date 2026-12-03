using StemSplitter.Core.Engine;
using StemSplitter.Core.Platform;
using StemSplitter.Hosting;

namespace StemSplitter.Hosting.Tests;

public class HostTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("stem-host").FullName;

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    [Fact]
    public async Task ForTests_swaps_in_the_fakes_and_temp_roots()
    {
        await using var host = StemSplitterHost.Create(HostOptions.ForTests(_temp));

        Assert.IsType<FakeAudioEngine>(host.Get<IAudioEngine>());
        Assert.IsType<ManualClock>(host.Get<IClock>());
        Assert.Same(host.Get<IClock>(), host.Get<ManualClock>());
        Assert.IsType<FakeWindowModel>(host.Get<IWindowModel>());
        Assert.IsType<AlwaysLicensed>(host.Get<ILicenseService>());
        Assert.IsType<NoUpdates>(host.Get<IUpdateService>());

        var paths = host.Get<IAppPaths>();
        Assert.StartsWith(_temp, paths.LibraryRoot);
        Assert.StartsWith(_temp, paths.DataRoot);
        Assert.False(host.Get<ICaptureProvider>().Supports(CaptureKind.System).Supported);
    }

    [Fact]
    public async Task Services_are_singletons()
    {
        await using var host = StemSplitterHost.Create(HostOptions.ForTests(_temp));
        Assert.Same(host.Get<IAudioEngine>(), host.Get<IAudioEngine>());
        Assert.Same(host.Get<IAppPaths>(), host.Get<IAppPaths>());
    }

    [Theory]
    [InlineData(PlatformKind.Windows, "Windows")]
    [InlineData(PlatformKind.Linux, "Linux")]
    public async Task Windows_and_Linux_stubs_report_a_readable_reason(PlatformKind os, string name)
    {
        var options = HostOptions.ForTests(_temp) with { UseFakes = false, Platform = os };
        await using var host = StemSplitterHost.Create(options);

        // Audio output: Linux is still a stub; Windows is the shared miniaudio engine (WindowsAudioEngineTests).
        var audio = host.Get<IAudioEngine>();
        if (os == PlatformKind.Linux)
        {
            Assert.False(audio.Output.Supported);
            Assert.Contains(name, audio.Output.Reason);
            Assert.Throws<NotSupportedException>(() => audio.Open(new AudioEngineConfig(null, null, 4)));
        }
        // Capture, permissions and shell integration: real on Windows (W4), so they work only when this runs on Windows.
        bool real = os == PlatformKind.Windows && OperatingSystem.IsWindows();
        var capture = host.Get<ICaptureProvider>().Supports(CaptureKind.App);
        Assert.Equal(real, capture.Supported);
        Assert.Equal(real, host.Get<IPermissions>().Supports(PermissionKind.SystemAudio).Supported);
        Assert.Equal(real, host.Get<IShellIntegration>().Availability.Supported);
        if (!real) Assert.False(string.IsNullOrWhiteSpace(capture.Reason));
    }

    [Fact]
    public async Task Production_host_for_windows_uses_the_shared_audio_engine_without_touching_a_device()
    {
        var options = HostOptions.ForTests(_temp) with { UseFakes = false, Platform = PlatformKind.Windows };
        await using var host = StemSplitterHost.Create(options);
        var audio = Assert.IsType<StemSplitter.Platform.Windows.WindowsAudioEngine>(host.Get<IAudioEngine>());
        Assert.IsAssignableFrom<StemSplitter.Platform.Audio.MiniAudioEngine>(audio);
        Assert.Equal(AudioEngineStatus.Closed, audio.Status);
    }

    [Fact]
    public async Task Production_host_for_macos_builds_without_touching_a_device()
    {
        var options = HostOptions.ForTests(_temp) with { UseFakes = false, Platform = PlatformKind.MacOS };
        await using var host = StemSplitterHost.Create(options);
        Assert.IsType<SystemClock>(host.Get<IClock>());
        Assert.NotNull(host.Get<IShellIntegration>());
        // M9: the shim-backed engine. Building the host loads the library at most; no device is opened.
        var audio = Assert.IsType<StemSplitter.Platform.Mac.MacAudioEngine>(host.Get<IAudioEngine>());
        Assert.Equal(StemSplitter.Core.Platform.AudioEngineStatus.Closed, audio.Status);
    }
}
