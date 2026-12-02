using System.Globalization;

namespace StemSplitter.Core.Tests.Live;

/// <summary>One click followed through a session: when it entered the tap and when it sounded, in host seconds.</summary>
/// <param name="NativeFrame">The click's frame in the capture, at the capture's rate.</param>
/// <param name="SessionSample">The same instant on the session's timeline (44.1 kHz).</param>
/// <param name="Segment">The playback run that played it (a run starts at every rejoin of the live edge).</param>
/// <param name="EnteredSeconds">When it entered the tap (the tap's own time stamp).</param>
/// <param name="SoundedSeconds">When it left the output (the frame left the queue, plus the output latency).</param>
public sealed record TracedClick(long NativeFrame, long SessionSample, int Segment, double EnteredSeconds, double SoundedSeconds)
{
    /// <summary>Entered the tap to sounded.</summary>
    public double DelaySeconds => SoundedSeconds - EnteredSeconds;
}

/// <summary>One playback run: from a restart at the live edge to the next restart (or the end).</summary>
/// <param name="Index">Position in the trace, from 0.</param>
/// <param name="Anchor">The session sample the run started at.</param>
/// <param name="LastPlayhead">The last playhead the run reported.</param>
/// <param name="StartSeconds">Host seconds of the restart report.</param>
public sealed record TracedSegment(int Index, long Anchor, long LastPlayhead, double StartSeconds);

/// <summary>A point of the queue-fill series: how far the playhead trailed what the capture had delivered.</summary>
/// <param name="Seconds">Host seconds since the trace began.</param>
/// <param name="FillSeconds">Captured session samples less the playhead, in seconds.</param>
public sealed record FillPoint(double Seconds, double FillSeconds);

/// <summary>
/// Reads a <see cref="StemSplitter.Core.Live.LiveTrace"/> and works out, for each click, how long it took from entering
/// the tap to leaving the output. The capture side and the playback side are each a count of frames read at known host
/// times; neither read is exact (the capture is polled every few milliseconds, the player reports every 15 ms), but a
/// read can never be earlier than the moment the frames arrived, so the lowest value of (read time minus frames over
/// rate) over a stretch of seconds is the arrival offset, to within a fraction of a millisecond.
/// </summary>
/// <remarks>
/// Entering the tap: the capture's arrival line less the tap's own offset (the tap's time stamp of a buffer's last frame
/// precedes the callback that delivers it by <see cref="TapStampOffsetSeconds"/>, measured in M15). Leaving the output:
/// the playback line plus the device-reported output latency (<c>PlaybackClock.OutputLatencySeconds</c>), which is the
/// player's own definition of how long after a frame leaves the queue it sounds. The envelope of each run is taken
/// separately, because a rejoin of the live edge changes the offset.
/// </remarks>
public sealed class LiveTraceAnalysis
{
    /// <summary>The tap's time stamp of a buffer's last frame precedes the callback that delivers it by this long (M15: 0.63 ms).</summary>
    public const double TapStampOffsetSeconds = 0.00063;

    /// <summary>How far each side of a read the lowest value is taken from.</summary>
    public const double EnvelopeSeconds = 10;

    private readonly List<(double T, long Native, long Session)> _pumps = new();
    private readonly List<(double T, long Playhead, bool Restarted)> _heads = new();
    private readonly List<(double T, long Frame)> _clicks = new();
    private readonly List<(double T, int Corrections, double Ratio, double FillError, long Windows, long Late)> _stats = new();
    private readonly double _ticksPerSecond;
    private double _origin = double.NaN;

    private LiveTraceAnalysis(int captureRate, int sessionRate, long delaySamples, double ticksPerSecond)
    {
        CaptureRate = captureRate;
        SessionRate = sessionRate;
        DelaySamples = delaySamples;
        _ticksPerSecond = ticksPerSecond;
    }

    /// <summary>The capture's rate.</summary>
    public int CaptureRate { get; }

    /// <summary>The session's rate (44100).</summary>
    public int SessionRate { get; }

    /// <summary>The session's fixed delay D, in session samples.</summary>
    public long DelaySamples { get; }

    /// <summary>D in seconds.</summary>
    public double DelaySeconds => (double)DelaySamples / SessionRate;

    /// <summary>Clicks the capture saw.</summary>
    public int ClickCount => _clicks.Count;

    /// <summary>Capture reads logged.</summary>
    public int PumpCount => _pumps.Count;

    /// <summary>Playhead reports logged.</summary>
    public int PlayheadCount => _heads.Count;

    /// <summary>The counters the session logged about once a second (host seconds, drift corrections, capture ratio, fill error seconds, windows run, late windows).</summary>
    public IReadOnlyList<(double Seconds, int Corrections, double Ratio, double FillError, long Windows, long Late)> Stats =>
        _stats.Select(s => (s.T, s.Corrections, s.Ratio, s.FillError, s.Windows, s.Late)).ToList();

    /// <summary>Reads a trace file.</summary>
    public static LiveTraceAnalysis Parse(IEnumerable<string> lines)
    {
        LiveTraceAnalysis? a = null;
        var inv = CultureInfo.InvariantCulture;
        foreach (string line in lines)
        {
            string[] f = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (f.Length == 0) continue;
            if (f[0] == "H")
            {
                a = new LiveTraceAnalysis(int.Parse(f[1], inv), int.Parse(f[2], inv), long.Parse(f[3], inv), double.Parse(f[4], inv));
                continue;
            }
            if (a is null || f.Length < 3) continue;
            double t = double.Parse(f[1], inv) / a._ticksPerSecond;
            if (double.IsNaN(a._origin)) a._origin = t;
            switch (f[0])
            {
                case "P": a._pumps.Add((t, long.Parse(f[2], inv), long.Parse(f[3], inv))); break;
                case "O": a._heads.Add((t, long.Parse(f[2], inv), f[3] == "1")); break;
                case "K": a._clicks.Add((t, long.Parse(f[2], inv))); break;
                case "S" when f.Length >= 7:
                    a._stats.Add((t, int.Parse(f[2], inv), double.Parse(f[3], inv), double.Parse(f[4], inv), long.Parse(f[5], inv), long.Parse(f[6], inv)));
                    break;
            }
        }
        return a ?? throw new InvalidDataException("the trace has no header line");
    }

    /// <summary>Reads a trace file from disk.</summary>
    public static LiveTraceAnalysis Load(string path) => Parse(File.ReadLines(path));

    /// <summary>The playback runs: one per restart at the live edge.</summary>
    public IReadOnlyList<TracedSegment> Segments()
    {
        var list = new List<TracedSegment>();
        for (int i = 0; i < _heads.Count; i++)
        {
            if (!_heads[i].Restarted && list.Count > 0) continue;
            int end = i + 1;
            while (end < _heads.Count && !_heads[end].Restarted) end++;
            list.Add(new TracedSegment(list.Count, _heads[i].Playhead, _heads[end - 1].Playhead, _heads[i].T - _origin));
        }
        return list;
    }

    /// <summary>
    /// Every click's journey. <paramref name="outputLatencySeconds"/> is the output device's reported latency. A click
    /// that a run played is listed once per run that played it (a rejoin can play the same samples twice).
    /// </summary>
    public IReadOnlyList<TracedClick> Clicks(double outputLatencySeconds)
    {
        var capture = new Envelope(_pumps.Select(p => (p.T, p.Native)).ToList(), CaptureRate);
        var runs = Runs();
        // A report at the anchor itself says nothing has been consumed yet (the restart report, and those before the device starts), so it is no evidence of when frames left the queue.
        var envelopes = runs.Select(r => new Envelope(r.Heads.Where(h => h.Playhead != r.Heads[0].Playhead).ToList(), SessionRate)).ToList();

        var result = new List<TracedClick>();
        foreach (var (_, frame) in _clicks)
        {
            double entered = capture.Time(frame) - TapStampOffsetSeconds;
            long session = (long)Math.Round(frame * (double)SessionRate / CaptureRate);
            for (int r = 0; r < runs.Count; r++)
            {
                if (session < runs[r].Heads[0].Playhead || session > runs[r].Heads[^1].Playhead) continue;
                double sounded = envelopes[r].Time(session) + outputLatencySeconds;
                result.Add(new TracedClick(frame, session, r, entered - _origin, sounded - _origin));
            }
        }
        return result;
    }

    /// <summary>
    /// How far the queue between capture and playback was at each playhead report: captured session samples (as of the
    /// latest capture read) less the playhead. Thinned to one point every <paramref name="everySeconds"/> seconds, each the mean of the reports in its slot.
    /// </summary>
    public IReadOnlyList<FillPoint> Fill(double everySeconds)
    {
        var points = new List<FillPoint>();
        if (_pumps.Count == 0) return points;
        int p = 0;
        double sum = 0;
        int n = 0;
        double slot = 0;
        foreach (var h in _heads)
        {
            while (p + 1 < _pumps.Count && _pumps[p + 1].T <= h.T) p++;
            if (_pumps[p].T > h.T) continue;
            double seconds = h.T - _origin;
            if (seconds - slot >= everySeconds && n > 0)
            {
                points.Add(new FillPoint(slot + everySeconds / 2, sum / n / SessionRate));
                slot += everySeconds;
                sum = 0;
                n = 0;
            }
            sum += _pumps[p].Session - h.Playhead;
            n++;
        }
        if (n > 0) points.Add(new FillPoint(slot + everySeconds / 2, sum / n / SessionRate));
        return points;
    }

    private List<(List<(double T, long Playhead)> Heads, int Index)> Runs()
    {
        var runs = new List<(List<(double T, long Playhead)> Heads, int Index)>();
        foreach (var h in _heads)
        {
            if (h.Restarted || runs.Count == 0) runs.Add((new List<(double, long)>(), runs.Count));
            runs[^1].Heads.Add((h.T, h.Playhead));
        }
        return runs;
    }

    /// <summary>Host time of a frame count: frames over rate plus the lowest (read time minus frames over rate) within <see cref="EnvelopeSeconds"/>.</summary>
    private sealed class Envelope
    {
        private readonly long[] _frames;
        private readonly double[] _offset;
        private readonly int _rate;

        public Envelope(List<(double T, long Frames)> reads, int rate)
        {
            _rate = rate;
            _frames = reads.Select(r => r.Frames).ToArray();
            int count = reads.Count;
            _offset = new double[count];
            if (count == 0) return;

            // Lowest (t - frames/rate) per whole second of host time, then the lowest of the blocks each side.
            double t0 = reads[0].T;
            int blocks = (int)(reads[^1].T - t0) + 1;
            var blockMin = Enumerable.Repeat(double.PositiveInfinity, blocks).ToArray();
            var blockOf = new int[count];
            for (int i = 0; i < count; i++)
            {
                int b = (int)(reads[i].T - t0);
                blockOf[i] = b;
                blockMin[b] = Math.Min(blockMin[b], reads[i].T - (double)reads[i].Frames / rate);
            }
            var smooth = new double[blocks];
            int reach = (int)EnvelopeSeconds;
            for (int b = 0; b < blocks; b++)
            {
                double min = double.PositiveInfinity;
                for (int k = Math.Max(0, b - reach); k <= Math.Min(blocks - 1, b + reach); k++) min = Math.Min(min, blockMin[k]);
                smooth[b] = min;
            }
            for (int i = 0; i < count; i++) _offset[i] = smooth[blockOf[i]];
        }

        /// <summary>The host time the frame count reached <paramref name="frame"/>.</summary>
        public double Time(long frame)
        {
            if (_frames.Length == 0) return double.NaN;
            int i = Array.BinarySearch(_frames, frame);
            if (i < 0) i = ~i;
            i = Math.Min(i, _frames.Length - 1);
            return (double)frame / _rate + _offset[i];
        }
    }
}

/// <summary>Summary statistics for a list of delays, in milliseconds.</summary>
public sealed record DelayStats(int Count, double MeanMs, double StdDevMs, double MinMs, double MaxMs, double P50Ms, double P99Ms)
{
    /// <summary>Statistics of <paramref name="seconds"/> (converted to milliseconds).</summary>
    public static DelayStats Of(IEnumerable<double> seconds)
    {
        var v = seconds.Select(s => s * 1000).OrderBy(x => x).ToArray();
        if (v.Length == 0) return new DelayStats(0, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN);
        double mean = v.Average();
        double sd = v.Length > 1 ? Math.Sqrt(v.Sum(x => (x - mean) * (x - mean)) / (v.Length - 1)) : 0;
        double At(double q) => v[Math.Min(v.Length - 1, (int)Math.Round(q * (v.Length - 1)))];
        return new DelayStats(v.Length, mean, sd, v[0], v[^1], At(0.5), At(0.99));
    }
}
