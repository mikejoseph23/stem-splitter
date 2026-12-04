#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Live;
using StemSplitter.Core.Platform;
using StemSplitter.Platform.Capture;
using StemSplitter.Platform.Linux;

namespace StemSplitter.Platform.Tests.Linux;

/// <summary>
/// The Linux capture provider over an engine that lists devices the way PulseAudio does (sinks, their monitors, inputs):
/// which source is "System", when the system is refused because Stem Splitter plays to the device it would capture, and
/// what it opens. No device is opened.
/// </summary>
public class LinuxCaptureProviderTests
{
    private const string Speakers = "alsa_output.pci-0000_00_1f.3.analog-stereo";
    private const string Headset = "alsa_output.usb-Headset-00.analog-stereo";
    private const string Mic = "alsa_input.pci-0000_00_1f.3.analog-stereo";

    private static readonly AudioDevice[] PulseOutputs =
    [
        new(Speakers, "Built-in Audio Analog Stereo", DeviceKind.Output, true),
        new(Headset, "USB Headset", DeviceKind.Output, false),
    ];

    private static readonly AudioDevice[] PulseInputs =
    [
        new(Speakers + ".monitor", "Monitor of Built-in Audio Analog Stereo", DeviceKind.Input, false),
        new(Headset + ".monitor", "Monitor of USB Headset", DeviceKind.Input, false),
        new(Mic, "Built-in Audio Analog Stereo", DeviceKind.Input, true),
    ];

    private static LinuxCaptureProvider Provider(string? chosenOutput, AudioDevice[]? outputs = null, AudioDevice[]? inputs = null) =>
        new(new ListedDevicesEngine(outputs ?? PulseOutputs, inputs ?? PulseInputs), () => chosenOutput);

    [Fact]
    public async Task Playing_to_the_default_device_refuses_the_system_and_says_how_to_get_round_it()
    {
        var provider = Provider(chosenOutput: null);

        var system = provider.Supports(CaptureKind.System);
        Assert.False(system.Supported);
        Assert.Contains("Built-in Audio Analog Stereo", system.Reason);
        Assert.Contains("another output device", system.Reason);
        Assert.Equal(PermissionState.Unsupported, await provider.CheckPermissionAsync(CaptureKind.System));

        // Listed: the microphone and the headset's monitor, never the monitor of the device Stem Splitter plays to.
        var targets = await provider.ListTargetsAsync();
        Assert.DoesNotContain(targets, t => t.Kind == CaptureKind.System);
        Assert.Equal(new[] { Headset + ".monitor", Mic }, targets.Select(t => t.Id));
        Assert.All(targets, t => Assert.Equal(CaptureKind.InputDevice, t.Kind));
    }

    [Fact]
    public async Task Playing_to_another_device_captures_the_default_devices_monitor_through_the_engine()
    {
        var provider = Provider(chosenOutput: Headset);

        Assert.True(provider.Supports(CaptureKind.System).Supported);
        Assert.Equal(PermissionState.Granted, await provider.CheckPermissionAsync(CaptureKind.System));
        var targets = await provider.ListTargetsAsync();
        var system = Assert.Single(targets, t => t.Kind == CaptureKind.System);
        Assert.Equal((Speakers + ".monitor", "System"), (system.Id, system.DisplayName));
        Assert.DoesNotContain(targets, t => t.Id == Headset + ".monitor");

        // The controller asks the player to hold the target's id open as the engine's input, as for a microphone.
        Assert.True(provider.ReadsThroughAudioEngine(CaptureKind.System));
        Assert.True(provider.ReadsThroughAudioEngine(CaptureKind.InputDevice));
        Assert.False(provider.SilencesSource(CaptureKind.System));
        using var stream = provider.Open(system, new CaptureOptions());
        Assert.IsType<EngineInputCaptureStream>(stream);
        Assert.Equal(new AudioFormat(44100, 2), stream.Format);
    }

    [Fact]
    public void Opening_the_monitor_of_the_device_stem_splitter_plays_to_is_refused()
    {
        var provider = Provider(chosenOutput: Headset);

        var ex = Assert.Throws<InvalidOperationException>(() =>
            provider.Open(new CaptureTarget(CaptureKind.InputDevice, Headset + ".monitor", "Monitor of USB Headset"), new CaptureOptions()));
        Assert.Contains("USB Headset", ex.Message);
        using var mic = provider.Open(new CaptureTarget(CaptureKind.InputDevice, Mic, "Built-in Audio Analog Stereo"), new CaptureOptions());
        Assert.IsType<EngineInputCaptureStream>(mic);
    }

    [Fact]
    public void A_chosen_output_that_is_gone_counts_as_the_default_as_the_player_does()
    {
        Assert.False(Provider(chosenOutput: "alsa_output.unplugged").Supports(CaptureKind.System).Supported);
    }

    [Fact]
    public async Task One_app_is_never_offered_and_its_reason_points_at_the_monitor_of_a_device_of_its_own()
    {
        var provider = Provider(chosenOutput: Headset);

        var app = provider.Supports(CaptureKind.App);
        Assert.False(app.Supported);
        Assert.Contains("Monitor of", app.Reason);
        Assert.Throws<NotSupportedException>(() => provider.Open(new CaptureTarget(CaptureKind.App, "1", "Player"), new CaptureOptions()));
        Assert.DoesNotContain(await provider.ListTargetsAsync(), t => t.Kind == CaptureKind.App);
    }

    [Fact]
    public async Task Without_monitor_sources_alsa_only_the_system_cannot_be_captured_but_inputs_can()
    {
        var provider = Provider(chosenOutput: null,
            outputs: [new("default", "Default ALSA Output", DeviceKind.Output, true)],
            inputs: [new("hw:1,0", "USB Microphone", DeviceKind.Input, true)]);

        Assert.Equal(LinuxCaptureProvider.NoMonitorReason, provider.Supports(CaptureKind.System).Reason);
        Assert.True(provider.Supports(CaptureKind.InputDevice).Supported);
        Assert.Equal(new[] { "hw:1,0" }, (await provider.ListTargetsAsync()).Select(t => t.Id));
    }

    [Fact]
    public async Task Without_the_audio_library_every_kind_says_why_and_nothing_is_listed()
    {
        var provider = new LinuxCaptureProvider(new UnsupportedAudioEngine("audio library not built"), () => null);

        foreach (var kind in new[] { CaptureKind.System, CaptureKind.InputDevice })
            Assert.Equal("audio library not built", provider.Supports(kind).Reason);
        Assert.Empty(await provider.ListTargetsAsync());
    }

    [Theory]
    [InlineData("sink.monitor", "sink", true)]
    [InlineData("sink.monitor", "other", false)]
    [InlineData("sink", "sink", false)]
    [InlineData("sink.monitor", null, false)]
    public void Monitor_names_follow_pulseaudio(string source, string? sink, bool expected) =>
        Assert.Equal(expected, LinuxCaptureProvider.IsMonitorOf(source, sink));

    [Fact]
    public async Task Linux_asks_for_no_permission()
    {
        var permissions = new LinuxPermissions();
        foreach (var kind in new[] { PermissionKind.Microphone, PermissionKind.SystemAudio })
        {
            Assert.True(permissions.Supports(kind).Supported);
            Assert.Equal(PermissionState.Granted, await permissions.CheckAsync(kind));
            Assert.Equal(PermissionState.Granted, await permissions.RequestAsync(kind));
        }
    }

    /// <summary>An engine that lists fixed devices and otherwise does nothing (it is never opened here).</summary>
    private sealed class ListedDevicesEngine(AudioDevice[] outputs, AudioDevice[] inputs) : IAudioEngine
    {
        private readonly UnsupportedAudioEngine _rest = new("not opened in these tests");

        public Capability Output => Capability.Yes;
        public Capability Monitoring => Capability.Yes;
        public IReadOnlyList<AudioDevice> Devices(DeviceKind kind) => kind == DeviceKind.Output ? outputs : inputs;
        public PlaybackClock Clock => _rest.Clock;
        public AudioEngineStatus Status => _rest.Status;
        public event Action<AudioEngineStatus>? StatusChanged { add { } remove { } }
        public void Open(AudioEngineConfig config) => _rest.Open(config);
        public void Start() => _rest.Start();
        public void Stop() => _rest.Stop();
        public void Close() => _rest.Close();
        public void ResetTaps() => _rest.ResetTaps();
        public int Write(ReadOnlySpan<float> stemFrames, uint generation) => _rest.Write(stemFrames, generation);
        public void Flush(uint newGeneration) => _rest.Flush(newGeneration);
        public void SetStemGain(int stem, float linear) => _rest.SetStemGain(stem, linear);
        public void SetMasterGain(float linear) => _rest.SetMasterGain(linear);
        public void SetMonitor(bool on, float linear) => _rest.SetMonitor(on, linear);
        public Capability TimeStretch => _rest.TimeStretch;
        public void SetSpeed(double speed) => _rest.SetSpeed(speed);
        public void SetTranspose(double semitones) => _rest.SetTranspose(semitones);
        public void ReadLevels(Span<float> stemPeaks, out float monitorPeak, out float masterPeak) => _rest.ReadLevels(stemPeaks, out monitorPeak, out masterPeak);
        public int ReadRecordTap(Span<float> stereoFrames) => _rest.ReadRecordTap(stereoFrames);
        public int ReadInput(Span<float> frames) => _rest.ReadInput(frames);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
