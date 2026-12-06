using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Platform.Audio;

namespace StemSplitter.Platform.Tests.Audio;

/// <summary>
/// When a speed trainer step is heard, through the real stretcher rendered offline: the player changes the speed when
/// the heard frame plus <see cref="SpeedTrainer.ChangeLead"/> reaches the wrap, and the new speed should be heard within
/// 50 ms of the wrap. Measured on the audio itself: tone bursts every 100 ms of source, whose output times follow the
/// old speed before the change and the new one after; the two fitted lines meet where the change took hold.
/// </summary>
public class TrainerStepTimingTests
{
    private const int Rate = 44100;
    private const int Period = 4410;      // a burst every 100 ms of source
    private const int Offset = 2205;      // the first burst's start, so none is cut by the stretcher's start
    private const int Burst = 882;        // 20 ms bursts
    private const int Block = 512;        // the render block; the feeder's step is about 15 ms, so this is finer than real
    private readonly ITestOutputHelper _out;

    public TrainerStepTimingTests(ITestOutputHelper output) => _out = output;

    /// <summary>One stem frame of the source: a Hann-windowed 1 kHz burst at the start of every period, silence between.</summary>
    private static float Source(long i)
    {
        long at = i - Offset;
        if (at < 0) return 0;
        long k = at % Period;
        if (k >= Burst) return 0;
        double w = 0.5 - 0.5 * Math.Cos(2 * Math.PI * k / Burst);
        return (float)(0.5 * w * Math.Sin(2 * Math.PI * 1000 * i / Rate));
    }

    private static long Heard(MiniAudioEngine e) => PlaybackSpeed.Heard(0, e.Clock, Rate);

    /// <summary>
    /// Renders at <paramref name="from"/>, switches to <paramref name="to"/> when the trigger reaches the wrap at source
    /// frame <paramref name="wrap"/>, and returns how far after the heard wrap (ms of output, negative before) the new
    /// speed took hold.
    /// </summary>
    private double Measure(double from, double to, long wrap, bool lead)
    {
        using var e = new MiniAudioEngine();
        Assert.True(e.Output.Supported, e.Output.Reason);
        e.OpenOffline(new AudioEngineConfig(null, null, 1));
        Assert.True(e.TimeStretch.Supported, e.TimeStretch.Reason);
        e.SetSpeed(from);

        long total = wrap + 3 * Rate;
        long written = 0;
        int outFrames = (int)(wrap / from + 3 * Rate / to) + Rate;
        var output = new float[outFrames * 2];
        var block = new float[Block * 2];
        var feed = new float[4096 * 2];
        int rendered = 0;
        bool switched = false;
        var heardAt = new List<(int Out, long Src)>(); // the clock's heard frame at the end of each block, to name the bursts
        while (rendered + Block <= outFrames)
        {
            // Keep about half a second queued, as the feeder does with a second.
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
            heardAt.Add((rendered, Heard(e)));
            if (!switched)
            {
                var clock = e.Clock;
                long ahead = lead ? SpeedTrainer.ChangeLead(clock, Rate, stretchedAfter: to != 1) : 0;
                if (Heard(e) + ahead >= wrap)
                {
                    e.SetSpeed(to);
                    switched = true;
                }
            }
        }
        Assert.True(switched);

        // Output time of each burst: the energy centroid of the output in a window around where the clock (within a few
        // ms) says the burst is heard. Burst j has its centre at source Offset + j * Period + Burst / 2.
        double Src(int j) => Offset + (double)j * Period + Burst / 2.0;
        double OutAt(double src)
        {
            int b = heardAt.FindIndex(h => h.Src >= src);
            if (b <= 0) return double.NaN;
            var (o0, s0) = heardAt[b - 1];
            var (o1, s1) = heardAt[b];
            return s1 == s0 ? o1 : o0 + (o1 - o0) * (src - s0) / (s1 - s0);
        }
        int half = (int)(0.45 * Period / Math.Max(from, to));
        var bursts = new Dictionary<int, double>();
        for (int j = 0; Src(j) < total; j++)
        {
            double c = OutAt(Src(j));
            if (double.IsNaN(c) || c - half < 0 || c + half >= rendered) continue;
            double sum = 0, weighted = 0;
            for (int i = (int)c - half; i < (int)c + half; i++)
            {
                double en = output[2 * i] * output[2 * i];
                sum += en;
                weighted += en * i;
            }
            if (sum > 0) bursts[j] = weighted / sum;
        }
        Assert.True(bursts.Count > 30, $"only {bursts.Count} bursts found");
        // Fit t = a + s / speed on each side, away from the change by more than a stretcher block.
        var before = bursts.Keys.Where(j => Src(j) < wrap - 0.25 * Rate && Src(j) > 0.3 * Rate).ToArray();
        var after = bursts.Keys.Where(j => Src(j) > wrap + 0.4 * Rate).ToArray();
        Assert.True(before.Length >= 5 && after.Length >= 5, $"{before.Length} bursts before, {after.Length} after");
        double a1 = before.Average(j => bursts[j] - Src(j) / from);
        double a2 = after.Average(j => bursts[j] - Src(j) / to);
        double spread1 = before.Max(j => Math.Abs(bursts[j] - Src(j) / from - a1));
        double spread2 = after.Max(j => Math.Abs(bursts[j] - Src(j) / to - a2));
        _out.WriteLine($"  {bursts.Count} bursts, {before.Length} fitted before and {after.Length} after; clock vs audio at the wrap: {(a1 + wrap / from - heardAt.First(h => h.Src >= wrap).Out) / Rate * 1000:F1} ms");
        // Where the lines meet, in source frames: a1 + s / from = a2 + s / to.
        double meet = (a2 - a1) / (1 / from - 1 / to);
        double delayMs = (meet - wrap) / from / Rate * 1000;
        _out.WriteLine($"{from:P0} to {to:P0}, lead {(lead ? "on" : "off")}: takes hold {delayMs:F1} ms after the heard wrap (fit spread {spread1 / Rate * 1000:F1} / {spread2 / Rate * 1000:F1} ms)");
        return delayMs;
    }

    [Theory]
    [InlineData(0.70, 0.75)]
    [InlineData(0.90, 0.95)]
    [InlineData(1.10, 1.20)]
    [InlineData(0.95, 1.00)]   // leaving the stretcher
    [InlineData(0.80, 0.70)]   // stepping down
    public void A_step_made_ahead_of_the_wrap_is_heard_within_50_ms_of_it(double from, double to)
    {
        long wrap = 3 * Rate + Offset - 220; // 5 ms before a burst, as a snapped loop's start is
        double naive = Measure(from, to, wrap, lead: false);
        double led = Measure(from, to, wrap, lead: true);
        _out.WriteLine($"without the lead {naive:F1} ms, with it {led:F1} ms");
        Assert.InRange(led, -50, 50);
    }
}
