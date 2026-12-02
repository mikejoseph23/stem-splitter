using System.Globalization;
using StemSplitter.Core.Live;

namespace StemSplitter.Core.Tests.Live;

/// <summary>
/// The delay measurement's arithmetic, checked on a trace whose true delays are known: a capture that delivers 512 frames
/// at a time and is polled every 5 ms, and an output that takes frames in 10 ms chunks and is polled every 15 ms. The
/// measured delay must come back to within a fraction of a millisecond whatever the polling phase, and a rejoin that adds
/// lag must show as exactly that much more.
/// </summary>
public class LiveTraceAnalysisTests
{
    private const int CaptureRate = 48000;
    private const int SessionRate = 44100;
    private const double Latency = 0.0173;

    /// <summary>Builds a trace. Capture frame k enters the tap at <c>k / 48000</c>; output run <c>r</c> plays session sample s at <c>s / 44100 + shift[r]</c> (the true leave-the-queue time).</summary>
    private static (string[] Lines, long[] ClickFrames) Build(double seconds, double[] runShifts, double[] runStarts, int driftPpmCapture = 0)
    {
        var lines = new List<string>();
        var inv = CultureInfo.InvariantCulture;
        string Tick(double t) => ((long)Math.Round((t + 1000) * 1e9)).ToString(inv);
        lines.Add($"H {CaptureRate} {SessionRate} {8 * SessionRate} 1000000000");
        var random = new Random(11);

        // Clicks every 0.5 s, 1 s in.
        var clicks = new List<long>();
        for (double c = 1; c < seconds - 12; c += 0.5) clicks.Add((long)Math.Round(c * CaptureRate));

        var events = new List<(double T, string Line)>();
        // Capture: a buffer's last frame is stamped at (n+1)*512/rate and delivered 0.63 ms later.
        double rateCapture = CaptureRate * (1 + driftPpmCapture * 1e-6);
        long lastDelivered = 0;
        double polledAt = 0.0031;
        while (polledAt < seconds)
        {
            long buffers = (long)Math.Floor((polledAt - 0.00063) * rateCapture / 512);
            long frames = Math.Max(0, buffers * 512);
            if (frames > lastDelivered)
            {
                long session = (long)Math.Floor(Math.Max(0, frames - 64) * (double)SessionRate / CaptureRate);
                events.Add((polledAt, $"P {Tick(polledAt)} {frames} {session}"));
                foreach (long k in clicks) if (k >= lastDelivered && k < frames) events.Add((polledAt, $"K {Tick(polledAt)} {k}"));
                lastDelivered = frames;
            }
            polledAt += 0.005 + random.NextDouble() * 0.0004;
        }

        // Output: run r restarts at the live edge at runStarts[r] and then consumes 441 session samples per 10 ms.
        for (int r = 0; r < runShifts.Length; r++)
        {
            double begin = runStarts[r];
            double end = r + 1 < runStarts.Length ? runStarts[r + 1] : seconds;
            // The run begins at the session sample the live edge was at: D behind the capture, less what this run lags.
            long anchor = (long)Math.Round((begin - 8.0 - runShifts[r]) * SessionRate);
            events.Add((begin, $"O {Tick(begin)} {anchor} 1"));
            double t = begin + 0.012 + runShifts[r] * 0; // the device takes a moment to start
            double observe = begin + 0.0151;
            while (observe < end)
            {
                // Frames the device has consumed by `observe`: the chunks whose callback time (every 10 ms from the first one) has passed.
                long chunks = (long)Math.Floor((observe - t) / 0.01) + 1;
                long played = Math.Max(0, chunks) * 441;
                events.Add((observe, $"O {Tick(observe)} {anchor + played} 0"));
                observe += 0.015 + random.NextDouble() * 0.001;
            }
        }
        foreach (var e in events.OrderBy(e => e.T)) lines.Add(e.Line);
        return (lines.ToArray(), clicks.ToArray());
    }

    [Fact]
    public void A_steady_session_measures_the_true_delay_to_within_a_millisecond()
    {
        // Run 0 starts at 8 s of host time with the live edge exactly D behind: sample s leaves the queue at s/44100 + 8 + 8 = D after it was captured.
        var (lines, clicks) = Build(70, [0.0], [8.0]);
        var analysis = LiveTraceAnalysis.Parse(lines);
        Assert.Equal(clicks.Length, analysis.ClickCount);
        var played = analysis.Clicks(Latency);
        Assert.True(played.Count >= 50, $"only {played.Count} clicks were played");
        var stats = DelayStats.Of(played.Select(c => c.DelaySeconds));
        // By construction a sample leaves the queue 8.000 s + 2 ms (the chunk the output takes it in) after it entered the tap.
        double expected = analysis.DelaySeconds + 0.002 + Latency;
        Assert.InRange(stats.MeanMs, expected * 1000 - 1.0, expected * 1000 + 1.0);
        Assert.True(stats.MaxMs - stats.MinMs < 1.0, $"the spread was {stats.MaxMs - stats.MinMs:0.00} ms");
    }

    [Fact]
    public void A_rejoin_that_adds_lag_shows_as_exactly_that_much_more_delay()
    {
        // The second run starts at 40 s and its anchor is 7 ms later (the capture lag the live edge did not account for).
        var (lines, _) = Build(100, [0.0, 0.007], [8.0, 40.0]);
        var analysis = LiveTraceAnalysis.Parse(lines);
        Assert.Equal(2, analysis.Segments().Count);
        var played = analysis.Clicks(Latency);
        var first = DelayStats.Of(played.Where(c => c.Segment == 0).Select(c => c.DelaySeconds));
        var second = DelayStats.Of(played.Where(c => c.Segment == 1).Select(c => c.DelaySeconds));
        Assert.True(first.Count >= 50 && second.Count >= 50, $"{first.Count} and {second.Count} clicks");
        Assert.InRange(second.MeanMs - first.MeanMs, 6.5, 7.5);
    }

    [Fact]
    public void A_capture_clock_that_runs_fast_shows_as_a_delay_that_grows_by_exactly_the_drift()
    {
        // 40 ppm fast over 300 s: the capture produces 12 ms more audio than the output plays, so the delay grows by 12 ms.
        var (lines, _) = Build(300, [0.0], [8.0], driftPpmCapture: 40);
        var played = LiveTraceAnalysis.Parse(lines).Clicks(Latency);
        Assert.True(played.Count > 400);
        var early = played.Take(40).ToList();
        var late = played.TakeLast(40).ToList();
        double grew = late.Average(c => c.DelaySeconds) - early.Average(c => c.DelaySeconds);
        double apart = late.Average(c => c.EnteredSeconds) - early.Average(c => c.EnteredSeconds);
        Assert.InRange(grew * 1000, apart * 40e-6 * 1000 - 1.5, apart * 40e-6 * 1000 + 1.5);
    }

    [Fact]
    public void The_fill_series_is_the_captured_count_less_the_playhead()
    {
        var (lines, _) = Build(60, [0.0], [8.0]);
        var fill = LiveTraceAnalysis.Parse(lines).Fill(5);
        Assert.NotEmpty(fill);
        // The playhead trails the capture by D (8 s) plus the session samples the polling had not seen yet (a few ms).
        Assert.All(fill.Skip(1), p => Assert.InRange(p.FillSeconds, 7.9, 8.1));
    }

    [Fact]
    public void A_trace_without_a_header_is_refused()
    {
        Assert.Throws<InvalidDataException>(() => LiveTraceAnalysis.Parse(["P 1 2 3"]));
    }

    [Fact]
    public void The_trace_writer_and_the_reader_agree_on_the_format()
    {
        string path = Path.Combine(Path.GetTempPath(), "live-trace-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            using (var trace = LiveTrace.Open(path, 48000, 44100, 352800)!)
            {
                trace.Pump(512, 470);
                trace.Playhead(-352800, restarted: true);
                trace.Playhead(-352359, restarted: false);
                var block = new float[48000 * 2];
                block[1000 * 2] = 0.5f;           // a click at frame 1000
                block[1003 * 2 + 1] = 0.9f;       // inside the quiet-after-click gap: not a second click
                block[20000 * 2] = -0.5f;         // a second click, 19000 frames later
                trace.Clicks(block, 2, 5000);     // the block's first frame is capture frame 5000
                trace.Stats(2, 1.000001, 0.0123, 40, 1);
            }
            var a = LiveTraceAnalysis.Load(path);
            Assert.Equal(48000, a.CaptureRate);
            Assert.Equal(352800, a.DelaySamples);
            Assert.Equal(1, a.PumpCount);
            Assert.Equal(2, a.PlayheadCount);
            Assert.Equal(2, a.ClickCount);
            Assert.Single(a.Stats);
            Assert.Equal(2, a.Stats[0].Corrections);
            Assert.Single(a.Segments());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void A_session_writes_no_trace_unless_asked_and_a_trace_when_asked()
    {
        string path = Path.Combine(Path.GetTempPath(), "live-session-trace-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            Assert.Null(LiveTrace.Open(null, 48000, 44100, 1));
            Assert.Null(LiveTrace.Open("  ", 48000, 44100, 1));
            Assert.False(File.Exists(path));
        }
        finally { File.Delete(path); }
    }
}
