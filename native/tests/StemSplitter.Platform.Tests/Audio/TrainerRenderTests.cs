using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Platform.Audio;
using StemSplitter.Tests;

namespace StemSplitter.Platform.Tests.Audio;

/// <summary>
/// A whole trained loop through the real stretcher, rendered offline: the loop's frames are queued pass after pass as the
/// feeder queues them, and the speed is changed ahead of each wrap that starts a step, as the player does (the heard frame
/// plus <see cref="SpeedTrainer.ChangeLead"/> reaching the wrap). A marker burst sits at the start of the loop. What is
/// checked is on the audio itself: one marker per pass (no wrap dropped or doubled), the distance between markers is the
/// pass's length at its speed to within one render block, and every source frame queued is consumed once.
/// </summary>
[Slow] // real shim and stretcher, rendered offline (about half a second); in the slow lane with the other tests that need the built audio library
public class TrainerRenderTests
{
    private const int Rate = 44100;
    private const int Loop = 22050;      // the loop: half a second of source
    private const int Block = 512;       // the render block, finer than the feeder's step
    private const int Burst = 441;       // the marker at the loop's start: 10 ms, a Hann-windowed 3 kHz burst
    private readonly ITestOutputHelper _out;

    public TrainerRenderTests(ITestOutputHelper output) => _out = output;

    /// <summary>
    /// One source frame: a quiet 882 Hz tone that is a whole number of periods in the loop (so it is continuous across a
    /// wrap) and the marker burst on top of it at the start of each pass.
    /// </summary>
    private static float Source(long i)
    {
        long q = i % Loop;
        double tone = 0.1 * Math.Sin(2 * Math.PI * 882 * q / Rate);
        if (q >= Burst) return (float)tone;
        double w = 0.5 - 0.5 * Math.Cos(2 * Math.PI * q / Burst);
        return (float)(tone + 0.8 * w * Math.Sin(2 * Math.PI * 3000 * q / Rate));
    }

    [Theory]
    [InlineData(70, 5, 2, 100, 16)]    // the default trainer to its target, and two passes past it
    [InlineData(100, 10, 1, 70, 5)]    // stepping down, leaving and re-entering the stretcher's bypass at 100 %
    [InlineData(60, 15, 3, 105, 8)]    // the biggest step, three passes each
    public void Each_pass_of_a_trained_loop_is_as_long_as_its_speed_says_and_no_wrap_drops_or_doubles_a_frame(int start, int step, int every, int target, int passes)
    {
        var plan = new SpeedTrainerPlan(start, step, every, target);
        Assert.Null(SpeedTrainer.Problem(plan));
        double Speed(int pass) => SpeedTrainer.SpeedAtPass(plan, pass) / 100.0;

        using var e = new MiniAudioEngine();
        Assert.True(e.Output.Supported, e.Output.Reason);
        e.OpenOffline(new AudioEngineConfig(null, null, 1));
        Assert.True(e.TimeStretch.Supported, e.TimeStretch.Reason);
        e.SetSpeed(Speed(1));

        long total = (long)passes * Loop;
        double outLength = Enumerable.Range(1, passes).Sum(p => Loop / Speed(p));
        int outFrames = (int)outLength + Rate; // the last pass plus the stretcher's tail
        var output = new float[outFrames * 2];
        var block = new float[Block * 2];
        var feed = new float[4096 * 2];
        long written = 0;
        int rendered = 0, nextPass = 2;
        var changedAt = new List<(int Pass, long Heard, int Out)>();
        long underruns = 0; // while there was still music to play: after the last frame the engine runs dry, by design
        while (rendered + Block <= outFrames)
        {
            while (written < total && written - e.Clock.FramesPlayed < Rate / 2)
            {
                int n = (int)Math.Min(4096, total - written);
                for (int f = 0; f < n; f++) feed[2 * f] = feed[2 * f + 1] = Source(written + f);
                int accepted = e.Write(feed.AsSpan(0, n * 2), 0);
                written += accepted;
                if (accepted < n) break;
            }
            e.RenderOffline(block);
            Array.Copy(block, 0, output, rendered * 2, Block * 2);
            rendered += Block;

            // The change the player makes: when the wrap of the next pass is within the lead of the heard frame.
            var clock = e.Clock;
            if (clock.FramesPlayed + 8192 < total) underruns = clock.Underruns; // the stretcher reads ahead of what it plays
            while (nextPass <= passes)
            {
                double next = Speed(nextPass);
                if (next == Speed(nextPass - 1)) { nextPass++; continue; }
                long ahead = SpeedTrainer.ChangeLead(clock, Rate, stretchedAfter: next != 1);
                if (PlaybackSpeed.Heard(0, clock, Rate) + ahead < (long)(nextPass - 1) * Loop) break;
                e.SetSpeed(next);
                changedAt.Add((nextPass, PlaybackSpeed.Heard(0, clock, Rate), rendered));
                nextPass++;
            }
        }
        Assert.Equal(passes + 1, nextPass); // every step was made
        Assert.Equal(0, underruns);

        // Every source frame queued was played exactly once: the heard frame ends at the end of the last pass, to within
        // what the stretcher still holds (a dropped wrap would fall short by a loop, a doubled one overshoot by it).
        long heard = PlaybackSpeed.Heard(0, e.Clock, Rate);
        _out.WriteLine($"{start} % to {target} %, {passes} passes: queued {written}, heard {heard}, held {e.Clock.HeldFrames:F0}");
        Assert.Equal(total, written);
        Assert.InRange(heard, total - 700, total + 100);

        // One marker per pass, found by the quiet tone's much louder burst.
        var markers = new List<double>();
        int gap = (int)(0.6 * Loop / 1.25); // no two markers are closer than this at the fastest speed
        int at = 0;
        while (at < rendered)
        {
            while (at < rendered && Math.Abs(output[2 * at]) < 0.3f) at++;
            if (at >= rendered) break;
            int from = Math.Max(0, at - 200), to = Math.Min(rendered, at + (int)(3.0 * Burst / 0.5));
            double sum = 0, weighted = 0;
            for (int i = from; i < to; i++)
            {
                double en = output[2 * i] * output[2 * i];
                sum += en;
                weighted += en * i;
            }
            markers.Add(weighted / sum);
            at += gap;
        }
        _out.WriteLine("markers at " + string.Join(", ", markers.Select(m => m.ToString("F0"))));
        Assert.Equal(passes, markers.Count);

        double worst = 0, cumulative = 0, worstCumulative = 0;
        for (int k = 0; k + 1 < passes; k++)
        {
            double expected = Loop / Speed(k + 1);
            double actual = markers[k + 1] - markers[k];
            cumulative += expected;
            double error = actual - expected;
            double drift = markers[k + 1] - markers[0] - cumulative;
            worst = Math.Max(worst, Math.Abs(error));
            worstCumulative = Math.Max(worstCumulative, Math.Abs(drift));
            _out.WriteLine($"pass {k + 1} at {Speed(k + 1):P0}: {actual:F0} frames (expected {expected:F0}), off by {error:F0}, total drift {drift:F0}");
            Assert.True(Math.Abs(error) <= Block, $"pass {k + 1} at {Speed(k + 1):P0} lasted {actual:F0} frames, expected {expected:F0} within {Block}");
        }
        _out.WriteLine($"worst pass {worst:F0} frames, worst drift {worstCumulative:F0} frames; block {Block}");
        Assert.True(worstCumulative <= 2 * Block, $"the passes drifted {worstCumulative:F0} frames from the plan");
    }
}
