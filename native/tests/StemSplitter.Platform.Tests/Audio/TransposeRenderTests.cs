using StemSplitter.Core.Player;
using StemSplitter.Platform.Audio;

namespace StemSplitter.Platform.Tests.Audio;

/// <summary>
/// The shim's transpose (the same Signalsmith stretcher as the speed), rendered offline through <c>sa_test_render</c>: a
/// transposed tone peaks a whole number of semitones away with the duration unchanged, alone and with a speed, and the
/// heard position stays continuous when a transpose engages or leaves the stretcher at speed 1.
/// </summary>
public class TransposeRenderTests
{
    private const int Rate = 44100;
    private const int Window = 16384; // a bin is 2.7 Hz
    private readonly ITestOutputHelper _out;

    public TransposeRenderTests(ITestOutputHelper output) => _out = output;

    private static float[] Sine(int stems, int frames, double hz, float amplitude) =>
        MixerRenderTests.Frames(stems, frames, (i, s, _) => s == 0 ? amplitude * (float)Math.Sin(2 * Math.PI * hz * i / Rate) : 0f);

    private static long Heard(MiniAudioEngine e) => PlaybackSpeed.Heard(0, e.Clock with { OutputLatencySeconds = 0 }, Rate);

    /// <summary>The centre frequency of the strongest DFT bin between <paramref name="lo"/> and <paramref name="hi"/> Hz (left channel, Hann window).</summary>
    private static double PeakHz(float[] stereo, int from, double lo, double hi)
    {
        var x = new double[Window];
        for (int i = 0; i < Window; i++) x[i] = stereo[2 * (from + i)] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (Window - 1)));
        int best = 0;
        double bestMag = -1;
        for (int k = (int)(lo * Window / Rate); k <= (int)(hi * Window / Rate) + 1; k++)
        {
            double re = 0, im = 0, w = 2 * Math.PI * k / Window;
            for (int i = 0; i < Window; i++) { re += x[i] * Math.Cos(w * i); im -= x[i] * Math.Sin(w * i); }
            double mag = re * re + im * im;
            if (mag > bestMag) { bestMag = mag; best = k; }
        }
        return best * (double)Rate / Window;
    }

    private static float[] RenderOut(MiniAudioEngine e, int frames)
    {
        var o = new float[frames * 2];
        var block = new float[512 * 2];
        for (int at = 0; at < frames; at += 512)
        {
            e.RenderOffline(block);
            Array.Copy(block, 0, o, at * 2, Math.Min(512, frames - at) * 2);
        }
        return o;
    }

    [Theory]
    [InlineData(2, 1.0)]
    [InlineData(-1, 1.0)]
    [InlineData(6, 1.0)]
    [InlineData(-6, 1.0)]
    [InlineData(-1, 0.75)]
    [InlineData(3, 0.75)]
    public async Task A_transposed_tone_peaks_that_many_semitones_away_and_the_duration_is_unchanged(int semitones, double speed)
    {
        await using var e = MixerRenderTests.Offline(4);
        const double hz = 440;
        Assert.Equal(Rate, e.Write(Sine(4, Rate, hz, 0.5f), 0)); // 1 s of source
        e.SetSpeed(speed);
        e.SetTranspose(semitones);

        int outFrames = (int)(0.6 * Rate);
        var o = RenderOut(e, outFrames);

        double expected = hz * Math.Pow(2, semitones / 12.0);
        double peak = PeakHz(o, Rate / 7, 200, 900); // past the fade in and the stretcher settling
        long heard = Heard(e);
        var clock = e.Clock;
        _out.WriteLine($"{semitones:+0;-0;0} st at {speed}: peak {peak:F1} Hz (expected {expected:F1}), taken {clock.FramesPlayed}, held {clock.HeldFrames:F0}, heard {heard} of {outFrames * speed:F0}");

        Assert.InRange(peak, expected - (double)Rate / Window, expected + (double)Rate / Window);
        Assert.Equal(speed, clock.Speed, 3);
        Assert.True(clock.HeldFrames > 0, "the stretcher runs while transposed, so it holds frames");
        // The source heard is the output length times the speed: a transpose alone does not change the duration.
        Assert.InRange(heard, (long)(outFrames * speed) - 600, (long)(outFrames * speed) + 600);
    }

    [Fact]
    public async Task Back_at_no_transpose_and_speed_1_the_mix_is_untouched_and_nothing_is_held()
    {
        await using var e = MixerRenderTests.Offline(1);
        e.SetTranspose(2);
        e.SetTranspose(0);
        var input = MixerRenderTests.Frames(1, 1000, (i, _, c) => (i % 97) / 100f * (c == 0 ? 1 : -1));
        e.Write(input, 0);
        var o = MixerRenderTests.Render(e, 1000);
        for (int i = 0; i < 2000; i++) Assert.Equal(input[i], o[i]);
        Assert.Equal(0, e.Clock.HeldFrames);
    }

    [Fact]
    public async Task The_heard_position_moves_on_smoothly_as_a_transpose_engages_and_leaves_at_speed_1()
    {
        await using var e = MixerRenderTests.Offline(2);
        e.Write(Sine(2, 80000, 220, 0.3f), 0);
        var block = new float[256 * 2];
        long last = 0;
        (int Transpose, double Speed)[] steps = [(0, 1), (2, 1), (0, 1), (-1, 1), (3, 1), (3, 0.75), (-1, 1), (0, 1)];
        foreach (var (transpose, speed) in steps)
        {
            e.SetTranspose(transpose);
            e.SetSpeed(speed);
            for (int b = 0; b < 30; b++)
            {
                e.RenderOffline(block);
                long heard = Heard(e);
                long step = heard - last;
                // Each 256-frame block moves the heard frame on by about 256 * speed: entering the stretcher primes it on
                // the frames about to play and leaving rewinds the ring by what it held, so nothing jumps or repeats.
                Assert.True(step >= -2 && step <= 256 + 40, $"at {transpose:+0;-0;0} st and speed {speed}, block {b}: the heard frame moved {step}");
                last = heard;
            }
            bool stretching = transpose != 0 || speed != 1;
            Assert.Equal(stretching, e.Clock.HeldFrames > 0);
        }
        Assert.Equal(0, e.Clock.Underruns);
    }

    [Fact]
    public async Task Transposes_outside_the_stretcher_range_are_refused()
    {
        await using var e = MixerRenderTests.Offline(1);
        Assert.Throws<ArgumentOutOfRangeException>(() => e.SetTranspose(25));
        Assert.Throws<ArgumentOutOfRangeException>(() => e.SetTranspose(-25));
        Assert.Throws<ArgumentOutOfRangeException>(() => e.SetTranspose(double.NaN));
    }
}
