using StemSplitter.Core.Platform;
using StemSplitter.Platform.Audio;

namespace StemSplitter.Platform.Tests.Audio;

/// <summary>
/// The shim's mix routine, rendered offline through <c>sa_test_render</c>: the same code the device callback runs, with
/// no device. Needs libstemaudio built (native/gate.sh builds it first).
/// </summary>
public class MixerRenderTests
{
    internal static MiniAudioEngine Offline(int stems)
    {
        var e = new MiniAudioEngine();
        Assert.True(e.Output.Supported, e.Output.Reason);
        e.OpenOffline(new AudioEngineConfig(null, null, stems));
        return e;
    }

    /// <summary>Interleaved stem frames where stem s, channel c of frame i is <paramref name="value"/>(i, s, c).</summary>
    internal static float[] Frames(int stems, int n, Func<int, int, int, float> value)
    {
        var f = new float[n * stems * 2];
        for (int i = 0; i < n; i++)
            for (int s = 0; s < stems; s++)
                for (int c = 0; c < 2; c++)
                    f[(i * stems + s) * 2 + c] = value(i, s, c);
        return f;
    }

    internal static float[] Render(MiniAudioEngine e, int frames, float[]? duplexIn = null)
    {
        var o = new float[frames * 2];
        e.RenderOffline(o, duplexIn);
        return o;
    }

    private static int Ramp => StemAudioNative.sa_ramp_frames();

    [Fact]
    public async Task Stems_sum_to_stereo()
    {
        await using var e = Offline(4);
        // stem s: left = 0.1 * (s + 1), right = -0.01 * (s + 1)
        Assert.Equal(64, e.Write(Frames(4, 64, (_, s, c) => c == 0 ? 0.1f * (s + 1) : -0.01f * (s + 1)), 0));
        var o = Render(e, 64);
        for (int i = 0; i < 64; i++)
        {
            Assert.Equal(1.0f, o[2 * i], 5);
            Assert.Equal(-0.1f, o[2 * i + 1], 5);
        }
    }

    [Fact]
    public void Ramp_is_about_15_ms()
    {
        Assert.Equal(662, Ramp);
    }

    [Fact]
    public async Task Gain_change_ramps_linearly_over_15_ms_then_holds()
    {
        await using var e = Offline(1);
        int n = Ramp + 100;
        e.Write(Frames(1, n, (_, _, _) => 1f), 0);
        e.SetStemGain(0, 0.25f);
        var o = Render(e, n);
        for (int i = 0; i < Ramp; i++)
        {
            float expected = 1f - 0.75f * (i + 1) / Ramp;
            Assert.InRange(o[2 * i], expected - 1e-4f, expected + 1e-4f);
            Assert.Equal(o[2 * i], o[2 * i + 1]);
        }
        for (int i = Ramp; i < n; i++) Assert.Equal(0.25f, o[2 * i]);
    }

    [Fact]
    public async Task A_new_target_mid_ramp_starts_from_the_current_gain()
    {
        await using var e = Offline(1);
        e.Write(Frames(1, 4 * Ramp, (_, _, _) => 1f), 0);
        e.SetStemGain(0, 0f);
        var first = Render(e, Ramp / 2);
        float mid = first[^2];
        Assert.InRange(mid, 0.49f, 0.51f);
        e.SetStemGain(0, 1f);
        var second = Render(e, 2 * Ramp);
        Assert.InRange(second[0], mid, mid + 0.01f);   // no jump
        for (int i = 1; i < Ramp; i++) Assert.True(second[2 * i] >= second[2 * i - 2]);
        Assert.Equal(1f, second[2 * Ramp]);
    }

    [Fact]
    public async Task Mute_reaches_exact_silence_and_other_stems_stay()
    {
        await using var e = Offline(2);
        int n = Ramp + 200;
        e.Write(Frames(2, n, (_, s, _) => s == 0 ? 0.5f : 0.25f), 0);
        e.SetStemGain(0, 0f);
        var o = Render(e, n);
        for (int i = Ramp; i < n; i++)
        {
            Assert.Equal(0.25f, o[2 * i]);
            Assert.Equal(0.25f, o[2 * i + 1]);
        }

        e.Write(Frames(2, 100, (_, s, _) => s == 0 ? 0.9f : 0f), 0);
        e.ReadLevels(new float[2], out _, out _);   // reset meters
        o = Render(e, 100);
        Assert.All(o, v => Assert.Equal(0f, v));
        var peaks = new float[2];
        e.ReadLevels(peaks, out _, out float master);
        Assert.Equal(0f, peaks[0]);
        Assert.Equal(0f, master);
    }

    [Fact]
    public async Task A_hard_panned_stem_meters_as_loud_as_the_same_signal_centered()
    {
        await using var e = Offline(3);
        var peaks = new float[3];
        e.ReadLevels(peaks, out _, out _);

        // stem 0 hard left, stem 1 hard right, stem 2 centered: the same 0.5 amplitude each
        e.Write(Frames(3, 64, (_, s, c) => s switch { 0 => c == 0 ? 0.5f : 0f, 1 => c == 1 ? 0.5f : 0f, _ => 0.5f }), 0);
        Render(e, 64);
        e.ReadLevels(peaks, out _, out _);
        Assert.Equal(0.5f, peaks[0], 6);
        Assert.Equal(0.5f, peaks[1], 6);
        Assert.Equal(0.5f, peaks[2], 6);
    }

    [Fact]
    public async Task Meters_are_post_fader_pre_master_and_reset_on_read()
    {
        await using var e = Offline(3);
        var peaks = new float[3];
        // Let the gain ramps settle on silence first, then clear the meters.
        e.SetStemGain(0, 0.5f);
        e.SetMasterGain(0.5f);
        e.Write(Frames(3, Ramp, (_, _, _) => 0f), 0);
        Render(e, Ramp);
        e.ReadLevels(peaks, out _, out _);

        // stem 0 peaks at 0.8 (on the right channel, one frame), stem 1 at 0.4, stem 2 silent
        e.Write(Frames(3, 64, (i, s, c) => s switch { 0 => c == 1 && i == 10 ? -0.8f : 0.1f, 1 => 0.4f, _ => 0f }), 0);
        Render(e, 64);
        e.ReadLevels(peaks, out float monitor, out float master);
        Assert.Equal(0.4f, peaks[0], 6);    // 0.8 * 0.5 stem gain; master not applied
        Assert.Equal(0.4f, peaks[1], 6);
        Assert.Equal(0f, peaks[2]);
        Assert.Equal(0f, monitor);
        Assert.Equal(0.5f * (0.05f + 0.4f), master, 5);   // left channel of a 0.1-frame: (0.1*0.5 + 0.4) * 0.5
        e.ReadLevels(peaks, out _, out master);
        Assert.All(peaks, p => Assert.Equal(0f, p));
        Assert.Equal(0f, master);
    }

    [Fact]
    public async Task Flush_never_plays_stale_audio_and_resets_the_clock()
    {
        await using var e = Offline(1);
        e.Write(Frames(1, 1000, (_, _, _) => 0.3f), 0);
        Render(e, 200);
        Assert.Equal(new PlaybackClock(200, 0, 0, 0), e.Clock with { OutputLatencySeconds = 0 });

        e.Flush(7);
        var clock = e.Clock;
        Assert.Equal(0, clock.FramesPlayed);       // reported at once, before the audio thread has switched
        Assert.Equal(7u, clock.Generation);
        Assert.Equal(0, e.Write(Frames(1, 10, (_, _, _) => 0.9f), 0));   // stale generation refused
        Assert.Equal(300, e.Write(Frames(1, 300, (_, _, _) => -0.2f), 7));

        var o = Render(e, 400);
        for (int i = 0; i < 300; i++) Assert.Equal(-0.2f, o[2 * i]);
        for (int i = 300; i < 400; i++) Assert.Equal(0f, o[2 * i]);
        clock = e.Clock;
        Assert.Equal(300, clock.FramesPlayed);
        Assert.Equal(7u, clock.Generation);
    }

    [Fact]
    public async Task Two_flushes_before_the_audio_thread_runs_keep_only_the_newest()
    {
        await using var e = Offline(1);
        e.Write(Frames(1, 100, (_, _, _) => 0.1f), 0);
        Render(e, 10);
        e.Flush(1);
        e.Write(Frames(1, 100, (_, _, _) => 0.2f), 1);
        e.Flush(2);
        e.Write(Frames(1, 50, (_, _, _) => 0.3f), 2);
        var o = Render(e, 50);
        Assert.All(Enumerable.Range(0, 50), i => Assert.Equal(0.3f, o[2 * i]));
        Assert.Equal(50, e.Clock.FramesPlayed);
        Assert.Equal(2u, e.Clock.Generation);
    }

    [Fact]
    public async Task Underrun_plays_silence_and_counts_one_episode()
    {
        await using var e = Offline(2);
        Render(e, 256);
        Assert.Equal(0, e.Clock.Underruns);       // nothing queued yet is not an underrun

        e.Write(Frames(2, 100, (_, _, _) => 0.25f), 0);
        var o = Render(e, 300);
        for (int i = 0; i < 100; i++) Assert.Equal(0.5f, o[2 * i]);
        for (int i = 100; i < 300; i++) { Assert.Equal(0f, o[2 * i]); Assert.Equal(0f, o[2 * i + 1]); }
        Assert.Equal(1, e.Clock.Underruns);
        Assert.Equal(100, e.Clock.FramesPlayed);

        Render(e, 300);
        Assert.Equal(1, e.Clock.Underruns);       // still the same episode
        Assert.Equal(500, e.Stats.UnderrunFrames);

        e.Write(Frames(2, 300, (_, _, _) => 0.25f), 0);
        Render(e, 300);
        Render(e, 10);
        Assert.Equal(2, e.Clock.Underruns);
        Assert.Equal(400, e.Clock.FramesPlayed);
    }

    [Fact]
    public async Task Write_accepts_whole_frames_up_to_the_ring_size()
    {
        await using var e = Offline(4);
        var block = Frames(4, 50_000, (_, _, _) => 0f);
        Assert.Equal(50_000, e.Write(block, 0));
        Assert.Equal(MiniAudioEngine.DefaultRingFrames - 50_000, e.Write(block, 0));
        Assert.Equal(0, e.Write(block, 0));
        Assert.Equal(MiniAudioEngine.DefaultRingFrames, e.QueuedFrames);
        Assert.Equal(0, e.Write(new float[7], 0));    // less than one frame of 8 floats
    }

    [Fact]
    public async Task Duplex_monitor_adds_input_before_master_and_record_tap_is_post_master()
    {
        await using var e = Offline(1);
        int n = Ramp + 100;
        e.Write(Frames(1, n, (_, _, _) => 0.2f), 0);
        var input = new float[n * 2];
        for (int i = 0; i < n; i++) { input[2 * i] = 0.4f; input[2 * i + 1] = -0.4f; }
        e.SetMonitor(true, 0.5f);
        e.SetMasterGain(0.5f);
        var o = Render(e, n, input);

        // settled: (0.2 + 0.4 * 0.5) * 0.5 = 0.2 left, (0.2 - 0.2) * 0.5 = 0 right
        Assert.Equal(0.2f, o[2 * (n - 1)], 5);
        Assert.Equal(0f, o[2 * (n - 1) + 1], 5);
        e.ReadLevels(new float[1], out float monitor, out _);
        Assert.Equal(0.2f, monitor, 5);

        var tap = new float[n * 2 + 20];
        Assert.Equal(n, e.ReadRecordTap(tap));
        Assert.Equal(o, tap.AsSpan(0, n * 2).ToArray());

        var raw = new float[n * 2];
        Assert.Equal(n, e.ReadInput(raw));
        Assert.Equal(input, raw);

        e.SetMonitor(false, 0.5f);
        e.Write(Frames(1, n, (_, _, _) => 0f), 0);
        o = Render(e, n, input);
        Assert.Equal(0f, o[2 * (n - 1)]);
    }

    [Fact]
    public async Task Reset_taps_drops_what_they_held()
    {
        await using var e = Offline(1);
        e.Write(Frames(1, 500, (_, _, _) => 0.1f), 0);
        Render(e, 500);
        e.ResetTaps();
        Assert.Equal(0, e.ReadRecordTap(new float[2000]));
        e.Write(Frames(1, 20, (_, _, _) => 0.1f), 0);
        Render(e, 20);
        Assert.Equal(20, e.ReadRecordTap(new float[2000]));
    }
}
