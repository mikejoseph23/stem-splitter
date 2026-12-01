using System.Text;
using StemSplitter.Core.Platform;
using StemSplitter.Platform.Audio;
using static StemSplitter.Platform.Tests.Audio.MixerRenderTests;

namespace StemSplitter.Platform.Tests.Audio;

/// <summary>The second-device input path, device events and the library probe, all without a device.</summary>
public class InputAndDeviceTests
{
    /// <summary>
    /// Simulates an input device whose clock runs <paramref name="ppm"/> fast against the output, both with their own
    /// callback sizes, for <paramref name="seconds"/> of audio. Returns the engine's stats at the end.
    /// </summary>
    private static async Task<(AudioEngineStats Stats, float[] LastOut)> RunDrift(double ppm, double seconds, int inBlock, int outBlock)
    {
        await using var e = Offline(1);
        e.SetMonitor(true, 1f);
        double inPerOut = 1 + ppm * 1e-6;
        var inBuf = new float[inBlock * 2];
        for (int i = 0; i < inBlock; i++) { inBuf[2 * i] = 0.5f; inBuf[2 * i + 1] = 0.5f; }
        var outBuf = new float[outBlock * 2];
        double owed = 0;
        long total = (long)(seconds * 44100);
        for (long played = 0; played < total; played += outBlock)
        {
            owed += outBlock * inPerOut;
            while (owed >= inBlock) { e.PushInputOffline(inBuf); owed -= inBlock; }
            e.RenderOffline(outBuf);
        }
        return (e.Stats, outBuf);
    }

    [Theory]
    [InlineData(500.0, 480, 512)]
    [InlineData(-300.0, 512, 441)]
    [InlineData(0.0, 256, 1024)]
    public async Task Separate_input_device_drift_is_absorbed_and_measured(double ppm, int inBlock, int outBlock)
    {
        var (s, last) = await RunDrift(ppm, 240, inBlock, outBlock);
        Assert.Equal(0, s.MonitorUnderruns);
        Assert.Equal(0, s.MonitorOverruns);
        Assert.Equal(0, s.MonitorResyncs);
        Assert.InRange(s.DriftPpm, ppm - 25, ppm + 25);
        Assert.InRange(s.MonitorFillSeconds, s.MonitorTargetSeconds - 0.005, s.MonitorTargetSeconds + 0.005);
        // A constant input comes out constant: the reader never inserted a gap or a glitch.
        Assert.All(last, v => Assert.Equal(0.5f, v, 5));
    }

    [Fact]
    public async Task Input_device_that_stops_makes_the_monitor_silent_and_counts()
    {
        await using var e = Offline(1);
        e.SetMonitor(true, 1f);
        var input = Enumerable.Repeat(0.5f, 256 * 2).ToArray();
        for (int i = 0; i < 16; i++) e.PushInputOffline(input);   // 4096 frames, then the device goes quiet
        var o = new float[512 * 2];
        for (int i = 0; i < 6; i++) e.RenderOffline(o);
        Assert.Equal(0, e.Stats.MonitorUnderruns);
        Assert.Equal(0.5f, o[^1], 5);
        for (int i = 0; i < 4; i++) e.RenderOffline(o);
        Assert.Equal(1, e.Stats.MonitorUnderruns);
        Assert.All(o, v => Assert.Equal(0f, v));
    }

    [Fact]
    public async Task Separate_input_feeds_the_raw_input_tap()
    {
        await using var e = Offline(1);
        var input = new float[300 * 2];
        for (int i = 0; i < input.Length; i++) input[i] = i * 0.001f;
        e.PushInputOffline(input);
        var raw = new float[1000];
        Assert.Equal(300, e.ReadInput(raw));
        Assert.Equal(input, raw.AsSpan(0, 600).ToArray());
    }

    [Fact]
    public async Task An_unrequested_stop_marks_the_device_lost_and_a_requested_one_does_not()
    {
        await using var e = Offline(1);
        e.NotifyOffline(StemAudioNative.NotifyStopped, wantRunning: false);
        Assert.False(e.LostOffline);
        e.NotifyOffline(StemAudioNative.NotifyStopped, wantRunning: true);
        Assert.True(e.LostOffline);
    }

    [Fact]
    public async Task A_dead_device_is_lost_and_a_reroute_is_counted()
    {
        await using var e = Offline(1);
        e.NotifyOffline(StemAudioNative.NotifyRerouted, wantRunning: true);
        Assert.False(e.LostOffline);
        Assert.Equal(1, e.Stats.Reroutes);
        e.NotifyOffline(StemAudioNative.NotifyDeviceDied, wantRunning: false);
        Assert.True(e.LostOffline);
    }

    [Fact]
    public async Task A_lost_input_device_leaves_the_output_playing()
    {
        await using var e = Offline(1);
        e.NotifyOffline(StemAudioNative.NotifyStopped, wantRunning: true, isInput: true);
        Assert.False(e.LostOffline);
        Assert.True(e.Stats.InputLost);
        e.NotifyOffline(StemAudioNative.NotifyRerouted, wantRunning: true, isInput: true);
        Assert.Equal(0, e.Stats.Reroutes);
    }

    [Fact]
    public async Task Missing_library_is_a_capability_not_a_crash()
    {
        await using var e = new MiniAudioEngine(() => throw new DllNotFoundException("libstemaudio"), MiniAudioEngine.DefaultRingFrames);
        Assert.False(e.Output.Supported);
        Assert.Equal("audio library not built; run native/shim/stemaudio/build.sh", e.Output.Reason);
        Assert.False(e.Monitoring.Supported);
        Assert.Empty(e.Devices(DeviceKind.Output));
        Assert.Equal(AudioEngineStatus.Closed, e.Status);
        Assert.Equal(default, e.Clock);
        var ex = Assert.Throws<NotSupportedException>(() => e.Open(new AudioEngineConfig(null, null, 4)));
        Assert.Equal(MiniAudioEngine.NotBuiltReason, ex.Message);
        e.Stop();
        e.Flush(1);
        e.SetMasterGain(0.5f);
        e.ReadLevels(new float[4], out _, out _);
        Assert.Equal(0, e.ReadRecordTap(new float[8]));
    }

    [Fact]
    public async Task Stale_library_is_refused()
    {
        await using var e = new MiniAudioEngine(() => StemAudioNative.AbiVersion + 1, MiniAudioEngine.DefaultRingFrames);
        Assert.Equal(Capability.No(MiniAudioEngine.StaleReason), e.Output);
    }

    [Fact]
    public async Task Built_library_matches_this_assembly()
    {
        await using var e = new MiniAudioEngine();
        Assert.True(e.Output.Supported, e.Output.Reason);
        Assert.Equal(StemAudioNative.DeviceRecordSize, StemAudioNative.sa_device_rec_size());
    }

    [Fact]
    public async Task Write_before_open_is_an_error_like_the_fake()
    {
        await using var e = new MiniAudioEngine();
        Assert.Throws<InvalidOperationException>(() => e.Write(new float[8], 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => e.Open(new AudioEngineConfig(null, null, 4, 48000)));
        Assert.Throws<ArgumentOutOfRangeException>(() => e.Open(new AudioEngineConfig(null, null, 0)));
    }

    [Fact]
    public void Device_record_parses_utf8_names_and_the_default_flag()
    {
        var rec = new byte[StemAudioNative.DeviceRecordSize];
        Encoding.UTF8.GetBytes("BuiltInSpeakerDevice").CopyTo(rec, 0);
        Encoding.UTF8.GetBytes("Haut-parleurs «Mac Studio»").CopyTo(rec, StemAudioNative.DeviceIdMax);
        BitConverter.GetBytes(1).CopyTo(rec, StemAudioNative.DeviceIsDefaultOffset);
        var d = MiniAudioEngine.ParseRecord(rec, DeviceKind.Output);
        Assert.Equal(new AudioDevice("BuiltInSpeakerDevice", "Haut-parleurs «Mac Studio»", DeviceKind.Output, true), d);
    }
}
