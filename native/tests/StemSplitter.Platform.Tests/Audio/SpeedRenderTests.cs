using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Platform.Audio;

namespace StemSplitter.Platform.Tests.Audio;

/// <summary>
/// The shim's time stretch (Signalsmith Stretch on the summed mix), rendered offline through <c>sa_test_render</c>: a
/// stretched tone keeps its pitch and level, the source consumed scales with the speed, and the clock's heard position
/// stays continuous in source frames through every change of speed.
/// </summary>
public class SpeedRenderTests
{
    private const int Rate = 44100;
    private readonly ITestOutputHelper _out;

    public SpeedRenderTests(ITestOutputHelper output) => _out = output;

    private static float[] Sine(int stems, int frames, double hz, float amplitude) =>
        MixerRenderTests.Frames(stems, frames, (i, s, _) => s == 0 ? amplitude * (float)Math.Sin(2 * Math.PI * hz * i / Rate) : 0f);

    /// <summary>Frequency from the mean spacing of rising zero crossings (left channel).</summary>
    private static double Frequency(float[] stereo, int from, int to)
    {
        int first = -1, last = -1, count = 0;
        for (int i = from + 1; i < to; i++)
        {
            if (stereo[2 * (i - 1)] < 0 && stereo[2 * i] >= 0)
            {
                if (first < 0) first = i;
                else count++;
                last = i;
            }
        }
        return count == 0 ? 0 : count * (double)Rate / (last - first);
    }

    private static double Rms(float[] stereo, int from, int to)
    {
        double sum = 0;
        for (int i = from; i < to; i++) sum += stereo[2 * i] * stereo[2 * i];
        return Math.Sqrt(sum / (to - from));
    }

    private static long Heard(MiniAudioEngine e) => PlaybackSpeed.Heard(0, e.Clock with { OutputLatencySeconds = 0 }, Rate);

    [Theory]
    [InlineData(0.5)]
    [InlineData(0.75)]
    [InlineData(1.25)]
    public async Task A_stretched_tone_keeps_its_pitch_and_level_and_the_source_used_scales_with_the_speed(double speed)
    {
        await using var e = MixerRenderTests.Offline(4);
        Assert.True(e.TimeStretch.Supported, e.TimeStretch.Reason);
        const double hz = 440;
        Assert.Equal(Rate, e.Write(Sine(4, Rate, hz, 0.5f), 0)); // 1 s of source
        e.SetSpeed(speed);

        int outFrames = (int)(0.6 * Rate);
        var o = new float[outFrames * 2];
        var block = new float[512 * 2];
        for (int at = 0; at < outFrames; at += 512)
        {
            e.RenderOffline(block);
            Array.Copy(block, 0, o, at * 2, Math.Min(512, outFrames - at) * 2);
        }

        // Skip the first 0.1 s (the fade in and the stretcher settling).
        double f = Frequency(o, Rate / 10, outFrames);
        double rms = Rms(o, Rate / 10, outFrames);
        long heard = Heard(e);
        var clock = e.Clock;
        _out.WriteLine($"speed {speed}: {f:F2} Hz, rms {rms:F4} (tone {0.5 / Math.Sqrt(2):F4}), taken {clock.FramesPlayed}, held {clock.HeldFrames:F0}, heard {heard} of {outFrames * speed:F0}");

        Assert.InRange(f, hz - 1, hz + 1);
        Assert.InRange(20 * Math.Log10(rms / (0.5 / Math.Sqrt(2))), -1.5, 1.5);
        Assert.Equal(speed, clock.Speed, 3);
        // The source heard is the output length times the speed: the stretcher starts aligned on the first frame.
        Assert.InRange(heard, (long)(outFrames * speed) - 600, (long)(outFrames * speed) + 600);
    }

    [Fact]
    public async Task At_speed_1_the_mix_is_untouched_and_nothing_is_held()
    {
        await using var e = MixerRenderTests.Offline(1);
        e.SetSpeed(0.5);
        e.SetSpeed(1);
        var input = MixerRenderTests.Frames(1, 1000, (i, _, c) => (i % 97) / 100f * (c == 0 ? 1 : -1));
        e.Write(input, 0);
        var o = MixerRenderTests.Render(e, 1000);
        for (int i = 0; i < 2000; i++) Assert.Equal(input[i], o[i]);
        Assert.Equal(new PlaybackClock(1000, 0, 0, 0), e.Clock with { OutputLatencySeconds = 0 });
    }

    [Fact]
    public async Task The_heard_position_moves_on_smoothly_through_changes_of_speed()
    {
        await using var e = MixerRenderTests.Offline(2);
        e.Write(Sine(2, 80000, 220, 0.3f), 0);
        var block = new float[256 * 2];
        long last = 0;
        double[] speeds = [1, 0.75, 0.5, 1, 1.25, 0.9, 1];
        foreach (double speed in speeds)
        {
            e.SetSpeed(speed);
            for (int b = 0; b < 40; b++)
            {
                e.RenderOffline(block);
                long heard = Heard(e);
                long step = heard - last;
                // Each 256-frame block moves the heard frame on by about 256 * speed, never back and never by a jump
                // (leaving the stretcher rewinds the ring by what it held, so nothing is skipped).
                Assert.True(step >= -2 && step <= 256 * 1.25 + 40, $"at speed {speed}, block {b}: the heard frame moved {step}");
                last = heard;
            }
        }
        Assert.Equal(0, e.Clock.Underruns);
    }

    [Fact]
    public async Task A_flush_while_slowed_down_starts_the_new_generation_at_its_first_frame()
    {
        await using var e = MixerRenderTests.Offline(1);
        e.SetSpeed(0.5);
        e.Write(Sine(1, 20000, 330, 0.3f), 0);
        MixerRenderTests.Render(e, 4096);
        e.Flush(1);
        Assert.Equal(0, e.Clock.FramesPlayed);
        Assert.Equal(0, e.Clock.HeldFrames);
        e.Write(Sine(1, 20000, 330, 0.3f), 1);
        MixerRenderTests.Render(e, 2048);
        long heard = Heard(e);
        Assert.InRange(heard, 1024 - 300, 1024 + 300);
    }

    [Theory]
    [InlineData(0.75, 0)]
    [InlineData(0.5, 0)]
    [InlineData(1.25, 0)]
    [InlineData(1.0, 3)]
    [InlineData(0.75, -1)]
    public async Task The_unstretched_click_channel_keeps_output_time_and_the_music_starts_on_the_beat_after_it(double speed, int transpose)
    {
        // Two stems: the music (silent through the count-in, then a tone) and the count-in's clicks, which the stretcher
        // leaves out. The player writes the clicks compressed by the speed (CountInMath); they must come out at one beat
        // of output time apart, as short as at speed 1, with the music starting on the next beat. A transpose runs the
        // stretcher even at speed 1, and the clicks keep their pitch.
        var e = new MiniAudioEngine();
        await using var _ = e;
        Assert.True(e.Output.Supported, e.Output.Reason);
        e.OpenOffline(new AudioEngineConfig(null, null, 2, UnstretchedStem: 1));
        e.SetSpeed(speed);
        e.SetTranspose(transpose);
        const int beats = 4;
        const double bpm = 240;
        long beatOut = CountInMath.BeatFrames(bpm, Rate);
        long beatSrc = (long)Math.Round(60.0 * Rate * speed / bpm); // a beat of output time, in stream frames at this speed
        long lead = beats * beatSrc;
        int total = (int)lead + Rate;
        var source = MixerRenderTests.Frames(2, total, (i, s, _) =>
            s == 1 ? CountInMath.Click(i, beatSrc, Rate, speed)
            : i >= lead ? 0.3f * (float)Math.Sin(2 * Math.PI * 440 * (i - lead) / Rate) : 0f);

        int outFrames = (int)(beats * beatOut + 0.5 * Rate);
        var o = new float[outFrames * 2];
        var block = new float[256 * 2];
        int written = 0;
        for (int at = 0; at < outFrames; at += 256)
        {
            if (written < total) written += e.Write(source.AsSpan(written * 4, (total - written) * 4), 0);
            e.RenderOffline(block);
            Array.Copy(block, 0, o, at * 2, Math.Min(256, outFrames - at) * 2);
        }

        int Onset(long from, long to, float threshold)
        {
            for (long i = from; i < to; i++) if (Math.Abs(o[2 * i]) > threshold) return (int)i;
            return -1;
        }
        double Peak(long from, long to)
        {
            double p = 0;
            for (long i = from; i < to; i++) p = Math.Max(p, Math.Abs(o[2 * i]));
            return p;
        }

        for (int k = 0; k < beats; k++)
        {
            long expected = k * beatOut;
            int onset = Onset(Math.Max(0, expected - beatOut / 2), expected + beatOut / 2, 0.05f);
            double peak = Peak(expected, expected + (long)(0.02 * Rate));
            double tail = Peak(expected + (long)(0.045 * Rate), expected + (long)(0.1 * Rate)); // the music's onset smear starts before its beat
            _out.WriteLine($"speed {speed}, transpose {transpose}, beat {k + 1}: onset {onset} (expected {expected}), peak {peak:F3}, tail {tail:F4}");
            Assert.InRange(onset, expected, expected + 64);
            Assert.InRange(peak, k == 0 ? 0.5 : 0.35, 1.0); // as loud as at speed 1 (0.9 accented, 0.6 others, decaying)
            Assert.True(tail < 0.01, $"beat {k + 1}: the tick rings on ({tail:F4}), so it went through the stretcher");
        }
        // The tick's pitch is the one written for speed 1 (1175 Hz on the beats after the first), whatever the transpose
        // (a semitone is 6 %, so the 5 % window tells them apart).
        double f = Frequency(o, (int)beatOut + 2, (int)(beatOut + 0.02 * Rate));
        _out.WriteLine($"tick {f:F0} Hz");
        Assert.InRange(f, 1175 * 0.95, 1175 * 1.05);

        // The music starts on the beat after the last click (within the stretcher's onset smear).
        long musicAt = beats * beatOut;
        int music = Onset(musicAt - beatOut / 2, outFrames, 0.15f);
        _out.WriteLine($"music onset {music} (expected {musicAt})");
        Assert.InRange(music, musicAt - (long)(0.02 * Rate), musicAt + (long)(0.02 * Rate));
    }

    [Fact]
    public async Task Speeds_outside_the_stretcher_range_are_refused()
    {
        await using var e = MixerRenderTests.Offline(1);
        Assert.Throws<ArgumentOutOfRangeException>(() => e.SetSpeed(0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => e.SetSpeed(3));
        Assert.Throws<ArgumentOutOfRangeException>(() => e.SetSpeed(double.NaN));
    }
}
