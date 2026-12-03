using StemSplitter.Core.Platform;
using StemSplitter.Platform.Linux;
using StemSplitter.Platform.Tests.Audio;
using StemSplitter.Tests;

namespace StemSplitter.Platform.Tests.Linux;

/// <summary>
/// The Linux engine on a real PulseAudio (or PipeWire) server: what it lists, and that a monitor source and an input
/// device deliver frames through the engine's input. Silent: the master gain is 0 throughout, and nothing is played into
/// the captured sources, so what arrives is the server's silence; the test counts frames, not sound. Under WSLg the
/// server has one sink (<c>RDPSink</c>, with its monitor) and one source (<c>RDPSource</c>).
/// </summary>
[Hardware]
[Collection(AudioDeviceCollection.Name)]
public class LinuxAudioHardwareTests
{
    private const int Rate = 44100;
    private readonly ITestOutputHelper _out;

    public LinuxAudioHardwareTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public async Task Lists_pulseaudio_sinks_and_sources_and_refuses_to_capture_what_it_plays_to()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("PulseAudio is Linux only");
        await using var engine = new LinuxAudioEngine();
        Assert.True(engine.Output.Supported, engine.Output.Reason);
        var outputs = engine.Devices(DeviceKind.Output);
        var inputs = engine.Devices(DeviceKind.Input);
        foreach (var d in outputs.Concat(inputs)) _out.WriteLine($"{d.Kind,-6} {(d.IsDefault ? "*" : " ")} {d.Name}  [{d.Id}]");
        _out.WriteLine($"backend: {engine.BackendName}");

        Assert.Equal("PulseAudio", engine.BackendName);
        var sink = Assert.Single(outputs, d => d.IsDefault);
        Assert.Contains(inputs, d => d.Id == sink.Id + LinuxCaptureProvider.MonitorSuffix);

        // Playing to the default sink: its monitor would hear the separated sound again, so the system is refused.
        var provider = new LinuxCaptureProvider(engine, () => null);
        var system = provider.Supports(CaptureKind.System);
        Assert.False(system.Supported);
        Assert.Contains(sink.Name, system.Reason);
        Assert.DoesNotContain(await provider.ListTargetsAsync(), t => t.Id == sink.Id + LinuxCaptureProvider.MonitorSuffix);
    }

    [Fact]
    public async Task A_monitor_source_and_an_input_device_deliver_frames_through_the_engines_input()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("PulseAudio is Linux only");
        await using var engine = new LinuxAudioEngine();
        var sink = engine.Devices(DeviceKind.Output).Single(d => d.IsDefault);
        var sources = engine.Devices(DeviceKind.Input);
        var monitor = sources.Single(d => d.Id == sink.Id + LinuxCaptureProvider.MonitorSuffix);
        var input = sources.FirstOrDefault(d => !d.Id.EndsWith(LinuxCaptureProvider.MonitorSuffix, StringComparison.Ordinal));

        foreach (var source in new[] { monitor, input })
        {
            if (source is null) { _out.WriteLine("no input device other than monitors"); continue; }
            engine.Open(new AudioEngineConfig(null, source.Id, 4));
            engine.SetMasterGain(0f);
            engine.ResetTaps();
            engine.Start();
            var buffer = new float[Rate * 2];
            long frames = 0;
            var until = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < until)
            {
                await Task.Delay(50, TestContext.Current.CancellationToken);
                frames += engine.ReadInput(buffer);
            }
            engine.Stop();
            engine.Close();
            double perSecond = frames / 3.0;
            _out.WriteLine($"{source.Name} [{source.Id}]: {frames} frames in 3 s ({perSecond:0} per second)");
            // About 44.1 k frames per second after the engine's conversion; the first callbacks start late.
            Assert.InRange(perSecond, Rate * 0.7, Rate * 1.1);
        }
    }

    [Fact]
    public async Task Plays_ten_seconds_silently_with_no_underrun()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("PulseAudio is Linux only");
        await using var engine = new LinuxAudioEngine();
        engine.Open(new AudioEngineConfig(null, null, 4));
        engine.SetMasterGain(0f);
        var block = new float[1024 * 8];
        long written = 0;
        while (written < Rate) written += engine.Write(block, 0);
        engine.Start();
        var until = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < until)
        {
            while (engine.QueuedFrames < Rate) { int n = engine.Write(block, 0); if (n == 0) break; written += n; }
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
        var clock = engine.Clock;
        engine.ReadLevels(new float[4], out _, out float master);
        var stats = engine.Stats;
        _out.WriteLine($"played {clock.FramesPlayed} frames, underruns {clock.Underruns}, latency {clock.OutputLatencySeconds * 1000:0.0} ms, callbacks {stats.Callbacks}");
        engine.Stop();

        Assert.Equal(0, clock.Underruns);
        Assert.Equal(0f, master);
        Assert.InRange(clock.FramesPlayed, Rate * 9L, Rate * 11L);
    }
}
