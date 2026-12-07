using System.Globalization;
using StemSplitter.Core.Library;
using StemSplitter.Core.Player;
using StemSplitter.Core.Tempo;

// LoopSeamBench: how far before its beat a snapped loop edge should sit (BeatSnap.LeadSeconds). A console program for
// measuring, not a test.
//
//   LoopSeamBench --library DIR [--max-lead-ms 20] [--hit-db 0.2] [--click-db 3] [--pass 0.95] [--reach-ms 15] [--dump TITLE]
//
// For every complete track in DIR (split first; tempo-bench.sh --keep leaves such a folder) it detects the grid as the
// player does, then loops every bar whose edges are trusted: a one-bar loop from the bar's edge to the next bar's edge,
// with each edge `lead` before its beat, as BeatSnap.EdgeAt places them. The wrap is rendered from the stem mix (all
// stems at 0 dB) with the player's declick (LoopMath.WrapGain over LoopMath.FadeFrames of PlayerOptions.LoopFadeFrames),
// the same gain StemPlayer.ApplyLoopFades applies, and compared with the same audio played straight through:
//
//   hit whole  the first hit after the wrap keeps its onset energy: the hit's attack is found in the drums near the beat
//              (where the drums' high band first reaches half its peak within --reach-ms either side), and the mix's high
//              band (first difference) from 1 ms before the attack to 25 ms after it loses no more than --hit-db against
//              the same span played straight through (anything before the loop start is not heard at all).
//   no click   the wrap adds nothing: the loudest 1 ms of high band within the fade either side of the seam is no more
//              than --click-db above the loudest 1 ms of the same span played straight through at either edge.
//
// It also prints how far before the detected beat each song's attacks are (--dump TITLE lists them bar by bar).
//
// A song passes a lead when at least --pass of its bars do both. The answer is the smallest lead that passes on every
// song. It is measured, not heard: whoever tunes it by ear starts here.

var options = Args.Parse(args);
string root = options.Required("library");
int maxLeadMs = int.Parse(options.TryGet("max-lead-ms") ?? "20", CultureInfo.InvariantCulture);
double hitDb = double.Parse(options.TryGet("hit-db") ?? "0.2", CultureInfo.InvariantCulture);
double clickDb = double.Parse(options.TryGet("click-db") ?? "3", CultureInfo.InvariantCulture);
double passShare = double.Parse(options.TryGet("pass") ?? "0.95", CultureInfo.InvariantCulture);
int reachMs = int.Parse(options.TryGet("reach-ms") ?? "15", CultureInfo.InvariantCulture);
int fadeFrames = new PlayerOptions().LoopFadeFrames;

using var library = new StemLibrary(root);
var tracks = library.List().Where(t => t.Complete).OrderBy(t => t.Title, StringComparer.OrdinalIgnoreCase).ToList();
if (tracks.Count == 0)
{
    Console.Error.WriteLine($"no complete tracks in {root}");
    return 2;
}

var leads = Enumerable.Range(0, maxLeadMs + 1).ToArray();
var passes = new Dictionary<int, bool>();
foreach (int ms in leads) passes[ms] = true;

Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
    $"Declick {fadeFrames} frames; hit whole within {hitDb} dB, no click within {clickDb} dB; a song passes at {passShare:P0} of its bars."));
Console.WriteLine();
Console.WriteLine("| Song | Lead (ms) | Bars | Hit whole | No click | Hit loss median / p95 (dB) | Seam excess p95 (dB) | Pass |");
Console.WriteLine("|---|---|---|---|---|---|---|---|");
foreach (var info in tracks)
{
    var mix = Signal.Mix(library, info);
    var high = Signal.FirstDifference(mix);
    var grid = TrackTempo.None.Apply(Detector.Run(library, info), info.NumSamples, info.SampleRate);
    var bars = grid.Bars.Zip(grid.Bars.Skip(1))
        .Where(p => grid.IsTrustedAt(grid.Beats[p.First]) && grid.IsTrustedAt(grid.Beats[p.Second]))
        .ToList();
    int sr = info.SampleRate;
    int window = sr / 1000; // 1 ms
    var drums = Signal.FirstDifference(Signal.Stem(library, info, TempoDetector.DrumsStem));
    var attacks = new Dictionary<int, long>();
    foreach (var (a, _) in bars) attacks[a] = Signal.Attack(drums, (long)Math.Round(grid.Beats[a]), reachMs * window, window);
    var early = attacks.Select(kv => (grid.Beats[kv.Key] - kv.Value) * 1000.0 / sr).OrderBy(v => v).ToList();
    if (options.TryGet("dump") == info.Title)
        foreach (var kv in attacks.OrderBy(kv => kv.Key))
            Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[seam] {grid.Beats[kv.Key] / sr:0.000} s: {(grid.Beats[kv.Key] - kv.Value) * 1000.0 / sr:0.0} ms early"));
    if (early.Count > 0)
        Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"[seam] {info.Title}: the attack is before the detected beat by (ms) p5 {Quantile(early, 0.05):0.0}, median {Quantile(early, 0.5):0.0}, p95 {Quantile(early, 0.95):0.0}, max {early[^1]:0.0}"));
    foreach (int ms in leads)
    {
        long lead = (long)Math.Round(ms / 1000.0 * sr);
        var losses = new List<double>();
        var excesses = new List<double>();
        int whole = 0, quiet = 0, both = 0, count = 0;
        foreach (var (a, b) in bars)
        {
            long start = (long)Math.Round(grid.Beats[a]) - lead;
            long end = (long)Math.Round(grid.Beats[b]) - lead;
            if (start < 20 * window || end + fadeFrames + 30 * window >= high.Length) continue;
            int fade = LoopMath.FadeFrames(start, end, fadeFrames);
            count++;

            // The first hit after the wrap against the same hit played straight through.
            long attack = attacks[a];
            double straight = 0, wrapped = 0;
            for (long i = attack - window; i < attack + 25 * window; i++)
            {
                double x = high[i];
                double g = i < start ? 0 : LoopMath.WrapGain(i, start, end, fade, afterWrap: true);
                straight += x * x;
                wrapped += x * x * g * g; // the gain is slow beside the samples, so its own difference is left out
            }
            double loss = straight <= 0 ? 0 : wrapped <= 0 ? 99 : 10 * Math.Log10(straight / wrapped);
            losses.Add(loss);

            // The seam: the wrap rendered as heard (the end fading out, then the start fading in) against both edges
            // played straight through, over the fade plus a millisecond either side.
            int span = fade + window;
            var seam = new float[2 * span + 1];
            float previous = mix[end - span - 1] * LoopMath.WrapGain(end - span - 1, start, end, fade, false);
            for (int i = -span; i <= span; i++)
            {
                long src = i < 0 ? end + i : start + i;
                float y = mix[src] * LoopMath.WrapGain(src, start, end, fade, afterWrap: i >= 0);
                seam[i + span] = y - previous;
                previous = y;
            }
            double heard = Signal.LoudestWindow(seam, 0, seam.Length, window);
            double reference = Math.Max(
                Signal.LoudestWindow(high, start - span, 2 * span + 1, window),
                Signal.LoudestWindow(high, end - span, 2 * span + 1, window));
            double excess = reference > 0 && heard > 0 ? 20 * Math.Log10(heard / reference) : 0;
            excesses.Add(excess);

            bool hitOk = loss <= hitDb, clickOk = excess <= clickDb;
            if (hitOk) whole++;
            if (clickOk) quiet++;
            if (hitOk && clickOk) both++;
        }
        bool pass = count > 0 && both >= passShare * count;
        if (!pass) passes[ms] = false;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"| {info.Title} | {ms} | {count} | {Pct(whole, count)} | {Pct(quiet, count)} | {Quantile(losses, 0.5):0.00} / {Quantile(losses, 0.95):0.00} | {Math.Round(Quantile(excesses, 0.95), 1) + 0.0:+0.0;-0.0;0.0} | {(pass ? "yes" : "no")} |"));
    }
}

int? smallest = leads.Cast<int?>().FirstOrDefault(ms => passes[ms!.Value]);
Console.WriteLine();
Console.WriteLine(smallest is { } best
    ? $"Smallest lead that passes on every song: {best} ms (BeatSnap.LeadSeconds = {best / 1000.0:0.000}, now {BeatSnap.LeadSeconds:0.000})."
    : $"No lead up to {maxLeadMs} ms passes on every song.");
return 0;

static string Pct(int n, int of) => of == 0 ? "-" : string.Create(CultureInfo.InvariantCulture, $"{100.0 * n / of:0} %");

static double Quantile(List<double> values, double q)
{
    if (values.Count == 0) return 0;
    var sorted = values.OrderBy(v => v).ToList();
    return sorted[(int)Math.Min(sorted.Count - 1, Math.Floor(q * sorted.Count))];
}

internal static class Detector
{
    /// <summary>The detector as the player runs it: one chunk handed over at a time; the last grid is what it keeps.</summary>
    public static BeatGrid Run(StemLibrary library, TrackInfo info)
    {
        BeatGrid? last = null;
        using var session = new TempoDetector(library).Open(info, g => last = g);
        var ready = new bool[info.NumChunks];
        for (int c = 0; c < info.NumChunks; c++)
        {
            ready[c] = true;
            session.ChunksReady(ready);
            if (!session.WaitIdle(TimeSpan.FromSeconds(60))) throw new TimeoutException($"{info.Title}: chunk {c} took over a minute");
        }
        return last ?? BeatGrid.None(info.SampleRate);
    }
}

internal static class Signal
{
    /// <summary>Every stem summed at 0 dB, channels averaged to mono.</summary>
    public static float[] Mix(StemLibrary library, TrackInfo info)
    {
        var mix = new float[info.NumSamples];
        int ch = Math.Max(1, info.Channels);
        for (int c = 0; c < info.NumChunks; c++)
        {
            var (start, _) = library.ChunkBounds(info.Id, c);
            int n = library.ChunkLength(info.Id, c);
            var buffer = library.ReadChunk(info.Id, c);
            for (int run = 0; run < info.Sources.Count * ch; run++)
                for (int i = 0; i < n; i++) mix[start + i] += buffer[run * n + i] / ch;
        }
        return mix;
    }

    /// <summary>One stem, channels averaged to mono (empty when the track has no such stem).</summary>
    public static float[] Stem(StemLibrary library, TrackInfo info, string name)
    {
        int s = info.Sources.ToList().FindIndex(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase));
        if (s < 0) return new float[info.NumSamples];
        var mono = new float[info.NumSamples];
        int ch = Math.Max(1, info.Channels);
        for (int c = 0; c < info.NumChunks; c++)
        {
            var (start, _) = library.ChunkBounds(info.Id, c);
            int n = library.ChunkLength(info.Id, c);
            var buffer = library.ReadChunk(info.Id, c);
            for (int k = 0; k < ch; k++)
                for (int i = 0; i < n; i++) mono[start + i] += buffer[(s * ch + k) * n + i] / ch;
        }
        return mono;
    }

    /// <summary>
    /// Where the hit near <paramref name="beat"/> starts: the loudest <paramref name="window"/> of
    /// <paramref name="x"/> within <paramref name="reach"/> either side, then back to the first window before it under
    /// half its level (the attack's rise).
    /// </summary>
    public static long Attack(float[] x, long beat, long reach, int window)
    {
        double Rms(long at)
        {
            double sum = 0;
            for (long i = at; i < at + window; i++) sum += x[i] * x[i];
            return Math.Sqrt(sum / window);
        }
        long from = Math.Max(0, beat - reach), to = Math.Min(x.Length - window, beat + reach);
        int step = Math.Max(1, window / 4);
        long peakAt = from;
        double peak = 0;
        for (long w = from; w <= to; w += step)
        {
            double r = Rms(w);
            if (r > peak) { peak = r; peakAt = w; }
        }
        long at = peakAt;
        while (at - step >= from && Rms(at - step) >= 0.5 * peak) at -= step;
        return at;
    }

    /// <summary>The high band: each sample minus the one before (a gentle high-pass that brings transients forward).</summary>
    public static float[] FirstDifference(float[] x)
    {
        var d = new float[x.Length];
        for (int i = 1; i < x.Length; i++) d[i] = x[i] - x[i - 1];
        return d;
    }

    /// <summary>The highest RMS of any <paramref name="window"/>-sample window within <paramref name="length"/> samples from <paramref name="from"/>.</summary>
    public static double LoudestWindow(float[] x, long from, long length, int window)
    {
        double best = 0;
        for (long w = from; w + window <= from + length; w += window / 2)
        {
            double sum = 0;
            for (long i = w; i < w + window; i++) sum += x[i] * x[i];
            best = Math.Max(best, Math.Sqrt(sum / window));
        }
        return best;
    }
}

/// <summary>A tiny <c>--key value</c> parser.</summary>
internal sealed class Args
{
    private readonly Dictionary<string, string> _values = new();

    public static Args Parse(string[] args)
    {
        var a = new Args();
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length)
                throw new ArgumentException($"usage: LoopSeamBench --library DIR [--max-lead-ms 20] [--hit-db 0.2] [--click-db 3] [--pass 0.95] [--reach-ms 15] [--dump TITLE] (at '{args[i]}')");
            a._values[args[i][2..]] = args[++i];
        }
        return a;
    }

    public string? TryGet(string key) => _values.TryGetValue(key, out var v) ? v : null;

    public string Required(string key) => TryGet(key) ?? throw new ArgumentException($"--{key} is required");
}
