using StemSplitter.Core.Platform;
using StemSplitter.Platform.Audio;
using StemSplitter.Platform.Tests.Audio;
using StemSplitter.Platform.Windows;
using StemSplitter.Tests;

namespace StemSplitter.Platform.Tests.Windows;

/// <summary>What can be known about the Windows engine without a Windows sound card (the hardware lane has the rest).</summary>
public class WindowsAudioEngineTests
{
    [Fact]
    public async Task It_is_the_shared_miniaudio_engine_and_opens_no_device_when_created()
    {
        await using var engine = new WindowsAudioEngine();
        Assert.IsAssignableFrom<MiniAudioEngine>(engine);
        Assert.Equal(AudioEngineStatus.Closed, engine.Status);
        // Built or not, it says so in a sentence instead of throwing: the library may be missing on the machine running this.
        if (!engine.Output.Supported) Assert.False(string.IsNullOrWhiteSpace(engine.Output.Reason));
    }
}

/// <summary>
/// The real default output device through WASAPI, on a Windows machine with one. Silent: the master gain is 0 in every test
/// here, so the box can be a server nobody sits at. Skipped everywhere else.
/// </summary>
[Hardware]
[Collection(AudioDeviceCollection.Name)]
public class WindowsAudioHardwareTests
{
    private const int Stems = 4;
    private const int Rate = 44100;

    private readonly ITestOutputHelper _out;

    public WindowsAudioHardwareTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public async Task The_backend_is_WASAPI_and_the_devices_have_readable_stable_ids()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("WASAPI is the Windows backend");
        await using var e = new WindowsAudioEngine();
        Assert.True(e.Output.Supported, e.Output.Reason);
        Assert.Equal("WASAPI", e.BackendName);

        var outputs = e.Devices(DeviceKind.Output);
        var inputs = e.Devices(DeviceKind.Input);
        foreach (var d in outputs.Concat(inputs)) _out.WriteLine($"{d.Kind,-6} {(d.IsDefault ? "*" : " ")} {d.Name}  [{d.Id}]");

        Assert.NotEmpty(outputs);
        Assert.Single(outputs, d => d.IsDefault);
        // A WASAPI endpoint id is text like "{0.0.0.00000000}.{guid}", not the hex of its UTF-16 bytes.
        Assert.All(outputs.Concat(inputs), d =>
        {
            Assert.StartsWith("{", d.Id);
            Assert.Contains("}.{", d.Id);
            Assert.False(string.IsNullOrWhiteSpace(d.Name));
        });
        Assert.Equal(outputs.Count, outputs.Select(d => d.Id).Distinct().Count());
        Assert.Equal(outputs.Select(d => d.Id), e.Devices(DeviceKind.Output).Select(d => d.Id));
    }

    [Fact]
    public async Task The_default_device_opens_by_its_id_and_runs_silently_without_an_underrun()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("WASAPI is the Windows backend");
        await using var e = new WindowsAudioEngine();
        Assert.True(e.Output.Supported, e.Output.Reason);
        var device = e.Devices(DeviceKind.Output).Single(d => d.IsDefault);
        e.Open(new AudioEngineConfig(device.Id, null, Stems));
        e.SetMasterGain(0f);

        const int seconds = 5;
        long written = 0;
        var block = new float[1024 * Stems * 2];
        void Fill(long upTo)
        {
            while (written < upTo)
            {
                for (int i = 0; i < 1024; i++)
                    for (int s = 0; s < Stems; s++)
                    {
                        float v = 0.01f * (float)Math.Sin(2 * Math.PI * (110 * (s + 1)) * (written + i) / Rate);
                        block[(i * Stems + s) * 2] = v;
                        block[(i * Stems + s) * 2 + 1] = v;
                    }
                int n = e.Write(block, 0);
                written += n;
                if (n < 1024) return;
            }
        }
        Fill(Rate);
        e.Start();
        var wall = System.Diagnostics.Stopwatch.StartNew();
        while (e.Clock.FramesPlayed < (long)seconds * Rate && wall.Elapsed < TimeSpan.FromSeconds(seconds + 10))
        {
            if (e.QueuedFrames < Rate) Fill(written + Rate / 2);
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        e.Stop();

        var clock = e.Clock;
        var stats = e.Stats;
        _out.WriteLine($"{device.Name}: {stats.DeviceSampleRate} Hz, period {stats.DevicePeriodFrames} frames, latency {clock.OutputLatencySeconds * 1000:0.0} ms, callbacks {stats.Callbacks}, played {clock.FramesPlayed}, underruns {clock.Underruns}");
        Assert.True(clock.FramesPlayed >= (long)seconds * Rate);
        Assert.Equal(0, clock.Underruns);
        Assert.True(stats.DeviceSampleRate >= 8000);
        Assert.True(clock.OutputLatencySeconds > 0);
        e.Close();
        Assert.Equal(AudioEngineStatus.Closed, e.Status);
    }

    [Fact]
    public async Task Output_selection_opens_every_listed_device_by_its_id_and_the_default_one_always_runs()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("WASAPI is the Windows backend");
        await using var e = new WindowsAudioEngine();
        Assert.True(e.Output.Supported, e.Output.Reason);
        var silence = new float[Rate / 4 * Stems * 2];
        int opened = 0;
        foreach (var device in e.Devices(DeviceKind.Output))
        {
            // Opening a device by id never changes the Windows default; the master gain is 0 before anything starts.
            try
            {
                e.Open(new AudioEngineConfig(device.Id, null, Stems));
                e.SetMasterGain(0f);
                e.Write(silence, 0);
                e.Start();
                await Task.Delay(500, TestContext.Current.CancellationToken);
                Assert.Equal(AudioEngineStatus.Running, e.Status);
                Assert.True(e.Clock.FramesPlayed > 0, $"{device.Name} played nothing");
                _out.WriteLine($"opened {device.Name}: {e.Stats.DeviceSampleRate} Hz, latency {e.Clock.OutputLatencySeconds * 1000:0.0} ms");
                opened++;
            }
            catch (InvalidOperationException ex) when (!device.IsDefault)
            {
                _out.WriteLine($"could not open {device.Name}: {ex.Message}");   // a virtual or unplugged endpoint may refuse; that is reported, not an error
            }
            finally { e.Close(); }
            Assert.Equal(AudioEngineStatus.Closed, e.Status);
        }
        Assert.True(opened >= 1);
    }

    [Fact]
    public async Task A_device_that_is_not_there_is_refused_with_a_sentence()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("WASAPI is the Windows backend");
        await using var e = new WindowsAudioEngine();
        Assert.True(e.Output.Supported, e.Output.Reason);
        var ex = Assert.Throws<InvalidOperationException>(() =>
            e.Open(new AudioEngineConfig("{0.0.0.00000000}.{00000000-0000-0000-0000-000000000000}", null, Stems)));
        Assert.False(string.IsNullOrWhiteSpace(ex.Message));
        Assert.Equal(AudioEngineStatus.Closed, e.Status);
    }
}
