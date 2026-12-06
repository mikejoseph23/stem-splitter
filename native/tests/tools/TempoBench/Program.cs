using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using StemSplitter.Core.Library;
using StemSplitter.Core.Tempo;

// TempoBench: how well the beat grid is detected on real songs. A console program for measuring, not a test.
//
//   TempoBench --library DIR [--truth FILE.csv] [--out FILE.json] [--sections SECONDS]
//
// For every complete track in the library folder DIR it runs BeatGrid.Detect on each stem, on the sum of all stems and
// on the mix the fallback uses (every stem but drums and vocals), then the detector as the player runs it (chunk by
// chunk through TempoDetector, timing each chunk), the whole-track fallback, and the mix alone (as if the song had no
// drums). It writes everything to FILE.json (default native/artifacts/bench/tempo-<date>.json) and prints a Markdown
// table. The truth file is CSV with a header: file,bpm,category,note. "file" is the song's file name (with or without
// its extension; the library keeps the name without it as the track's title), "bpm" the true tempo (empty when not
// known), "note" says where it came from. --sections prints the detected tempo in sections of that many seconds (a line
// fitted to the beats in each), to see drift and to measure a true tempo where no published one is known.
// tempo-bench.sh beside this folder splits songs into a temp library first.

var options = Args.Parse(args);
string root = options.Required("library");
var truth = options.TryGet("truth") is { } truthFile ? Truth.Read(truthFile) : new Dictionary<string, Truth>(StringComparer.OrdinalIgnoreCase);
string outPath = options.TryGet("out") ?? DefaultOut();

using var library = new StemLibrary(root);
var tracks = library.List().Where(t => t.Complete).OrderBy(t => t.Title, StringComparer.OrdinalIgnoreCase).ToList();
if (tracks.Count == 0)
{
    Console.Error.WriteLine($"no complete tracks in {root}");
    return 2;
}

var results = new List<TrackResult>();
foreach (var info in tracks)
{
    Console.Error.WriteLine($"[tempo-bench] {info.Title} ({info.Duration:0} s)");
    var stems = Audio.Stems(library, info);
    var t = truth.GetValueOrDefault(info.Title) ?? truth.GetValueOrDefault(Path.GetFileNameWithoutExtension(info.Title));
    var sources = new Dictionary<string, SourceResult>();
    foreach (var (name, mono) in stems) sources[name] = SourceResult.Of(BeatGrid.Detect(mono, info.SampleRate), t);
    sources["sum"] = SourceResult.Of(BeatGrid.Detect(Audio.Sum(stems.Values), info.SampleRate), t);
    var mix = Audio.Sum(stems.Where(kv => !IsDrums(kv.Key) && !IsVocals(kv.Key)).Select(kv => kv.Value));
    var drums = stems.FirstOrDefault(kv => IsDrums(kv.Key)).Value ?? [];
    if (mix.Length > 0) sources["mix"] = SourceResult.Of(BeatGrid.Detect(mix, info.SampleRate), t);
    sources["fallback-whole"] = SourceResult.Of(BeatGrid.Detect(drums, mix, info.SampleRate), t);
    sources["no-drums"] = SourceResult.Of(BeatGrid.Detect([], mix, info.SampleRate), t);

    var (grid, perChunk) = Detector.Run(library, info);
    if (options.TryGet("sections") is { } sectionText) Sections.Print(info.Title, grid, double.Parse(sectionText, CultureInfo.InvariantCulture));
    results.Add(new TrackResult(info.Title, info.Id, Math.Round(info.Duration, 1), t, SourceResult.Of(grid, t), perChunk, sources));
}

var report = new Report(DateTimeOffset.UtcNow, Path.GetFullPath(root), results);
Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
File.WriteAllText(outPath, JsonSerializer.Serialize(report, Json.Options));
Console.WriteLine(Table.Markdown(results));
Console.WriteLine($"Report: {Path.GetFullPath(outPath)}");
return 0;

static bool IsDrums(string stem) => string.Equals(stem, TempoDetector.DrumsStem, StringComparison.OrdinalIgnoreCase);
static bool IsVocals(string stem) => string.Equals(stem, TempoDetector.VocalsStem, StringComparison.OrdinalIgnoreCase);

static string DefaultOut()
{
    // native/artifacts/bench, found from the build output (native/artifacts/bin/TempoBench/...).
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "StemSplitter.slnx"))) dir = dir.Parent;
    string native = dir?.FullName ?? Directory.GetCurrentDirectory();
    return Path.Combine(native, "artifacts", "bench", $"tempo-{DateTime.Now:yyyyMMdd-HHmmss}.json");
}

internal sealed record Report(DateTimeOffset Created, string Library, IReadOnlyList<TrackResult> Tracks);

internal sealed record TrackResult(string File, string Id, double Seconds, Truth? Truth, SourceResult Detector, ChunkTiming Timing,
    IReadOnlyDictionary<string, SourceResult> Sources);

internal sealed record ChunkTiming(int Chunks, double MeanMs, double MaxMs, double TotalMs);

/// <summary>One detection: the tempo, how sure, the beats, where they came from, and how it compares with the truth.</summary>
internal sealed record SourceResult(double Bpm, double Confidence, bool Usable, int Beats, string Source, double? ErrorPercent, string? Octave)
{
    public static SourceResult Of(BeatGrid grid, Truth? truth)
    {
        double? error = null;
        string? octave = null;
        if (truth?.Bpm is { } bpm && grid.Bpm > 0)
        {
            error = Math.Round(100 * (grid.Bpm - bpm) / bpm, 2);
            octave = OctaveOf(grid.Bpm / bpm);
        }
        return new SourceResult(grid.Bpm, grid.Confidence, grid.IsUsable, grid.Beats.Count, grid.Source.ToString().ToLowerInvariant(), error, octave);
    }

    /// <summary>"right" within 4 % of the true tempo, else the musical ratio it is off by, else "wrong".</summary>
    private static string OctaveOf(double ratio)
    {
        foreach (var (r, name) in new[] { (1.0, "right"), (0.5, "half"), (2.0, "double"), (2.0 / 3, "2:3"), (1.5, "3:2"), (0.25, "quarter"), (4.0, "4x") })
            if (Math.Abs(ratio / r - 1) <= 0.04) return name;
        return "wrong";
    }
}

/// <summary>A row of the truth file.</summary>
internal sealed record Truth(string File, double? Bpm, string Category, string Note)
{
    public static Dictionary<string, Truth> Read(string path)
    {
        var map = new Dictionary<string, Truth>(StringComparer.OrdinalIgnoreCase);
        var lines = System.IO.File.ReadAllLines(path).Where(l => !string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith('#')).ToList();
        foreach (var line in lines.Skip(1)) // the header
        {
            var cells = Csv.Split(line);
            string file = cells[0].Trim();
            if (file.Length == 0) continue;
            double? bpm = cells.Count > 1 && double.TryParse(cells[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double b) ? b : null;
            var row = new Truth(file, bpm, cells.Count > 2 ? cells[2].Trim() : "", cells.Count > 3 ? cells[3].Trim() : "");
            map[file] = row;
            map[Path.GetFileNameWithoutExtension(file)] = row;
        }
        return map;
    }
}

internal static class Csv
{
    /// <summary>Splits one CSV line: commas, with double quotes around a cell that holds one.</summary>
    public static List<string> Split(string line)
    {
        var cells = new List<string>();
        var cell = new System.Text.StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { cell.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else cell.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { cells.Add(cell.ToString()); cell.Clear(); }
            else cell.Append(c);
        }
        cells.Add(cell.ToString());
        return cells;
    }
}

internal static class Detector
{
    /// <summary>
    /// Runs the detector as the player does: one chunk handed over at a time, waiting for each to be analysed. The time
    /// per chunk is the wall time from handing it over to idle (on the detector's below-normal thread).
    /// </summary>
    public static (BeatGrid Grid, ChunkTiming Timing) Run(StemLibrary library, TrackInfo info)
    {
        BeatGrid? last = null;
        using var session = new TempoDetector(library).Open(info, g => last = g);
        var ready = new bool[info.NumChunks];
        var times = new List<double>();
        for (int c = 0; c < info.NumChunks; c++)
        {
            ready[c] = true;
            var sw = Stopwatch.StartNew();
            session.ChunksReady(ready);
            if (!session.WaitIdle(TimeSpan.FromSeconds(60))) throw new TimeoutException($"{info.Title}: chunk {c} took over a minute");
            times.Add(sw.Elapsed.TotalMilliseconds);
        }
        var timing = new ChunkTiming(times.Count, Math.Round(times.Average(), 1), Math.Round(times.Max(), 1), Math.Round(times.Sum(), 1));
        return (last ?? BeatGrid.None(info.SampleRate), timing);
    }
}

internal static class Sections
{
    /// <summary>
    /// The tempo in each section: a straight line fitted to the beats there by least squares (beat number against
    /// time), over runs of beats whose intervals are within 15 % of the section's median, and the beats' confidence.
    /// </summary>
    public static void Print(string title, BeatGrid grid, double seconds)
    {
        var line = new System.Text.StringBuilder($"[sections] {title}:");
        double sr = grid.SampleRate;
        double end = grid.Beats.Count > 0 ? grid.Beats[^1] / sr : 0;
        for (double from = 0; from < end; from += seconds)
        {
            var idx = Enumerable.Range(0, grid.Beats.Count).Where(i => grid.Beats[i] / sr >= from && grid.Beats[i] / sr < from + seconds).ToList();
            if (idx.Count < 4) { line.Append(string.Create(CultureInfo.InvariantCulture, $" {from:0}s: --")); continue; }
            var intervals = idx.Skip(1).Select(i => grid.Beats[i] - grid.Beats[i - 1]).OrderBy(v => v).ToList();
            double median = intervals[intervals.Count / 2];
            // Number the beats by whole periods from the first, so a missing beat does not bend the line.
            var xs = idx.Select(i => Math.Round((grid.Beats[i] - grid.Beats[idx[0]]) / median)).ToArray();
            var ys = idx.Select(i => grid.Beats[i] / sr).ToArray();
            double mx = xs.Average(), my = ys.Average();
            double slope = xs.Zip(ys).Sum(p => (p.First - mx) * (p.Second - my)) / xs.Sum(x => (x - mx) * (x - mx));
            double sure = idx.Average(i => grid.Strength[i]);
            line.Append(string.Create(CultureInfo.InvariantCulture, $" {from:0}s: {60 / slope:0.0}@{sure:0.00}"));
        }
        Console.Error.WriteLine(line);
    }
}

internal static class Audio
{
    /// <summary>Every stem of a complete track as mono (channels averaged), in source order.</summary>
    public static Dictionary<string, float[]> Stems(StemLibrary library, TrackInfo info)
    {
        var result = new Dictionary<string, float[]>();
        foreach (var s in info.Sources) result[s] = new float[info.NumSamples];
        int ch = Math.Max(1, info.Channels);
        for (int c = 0; c < info.NumChunks; c++)
        {
            var (start, _) = library.ChunkBounds(info.Id, c);
            int n = library.ChunkLength(info.Id, c);
            var buffer = library.ReadChunk(info.Id, c);
            for (int s = 0; s < info.Sources.Count; s++)
            {
                var dest = result[info.Sources[s]];
                for (int k = 0; k < ch; k++)
                {
                    int run = (s * ch + k) * n;
                    for (int i = 0; i < n; i++) dest[start + i] += buffer[run + i] / ch;
                }
            }
        }
        return result;
    }

    public static float[] Sum(IEnumerable<float[]> parts)
    {
        float[]? sum = null;
        foreach (var p in parts)
        {
            sum ??= new float[p.Length];
            for (int i = 0; i < p.Length; i++) sum[i] += p[i];
        }
        return sum ?? [];
    }
}

internal static class Table
{
    public static string Markdown(IReadOnlyList<TrackResult> results)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("| Song | Category | True bpm | Detected bpm | Source | Confidence | Trusted | Error | Octave | Drums only | Mix alone (no drums) | ms per chunk (mean / max) |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var r in results)
        {
            var d = r.Detector;
            string trueBpm = r.Truth?.Bpm is { } b ? b.ToString("0.#", CultureInfo.InvariantCulture) : "?";
            string error = d.ErrorPercent is { } e ? string.Create(CultureInfo.InvariantCulture, $"{e:+0.00;-0.00;0.00} %") : "";
            string Brief(string key) => r.Sources.TryGetValue(key, out var s)
                ? string.Create(CultureInfo.InvariantCulture, $"{s.Bpm:0.0} @ {s.Confidence:0.00}") : "";
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"| {r.File} | {r.Truth?.Category} | {trueBpm} | {d.Bpm:0.00} | {d.Source} | {d.Confidence:0.00} | {(d.Usable ? "yes" : "no")} | {error} | {d.Octave} | {Brief("drums")} | {Brief("no-drums")} | {r.Timing.MeanMs:0} / {r.Timing.MaxMs:0} |"));
        }
        return sb.ToString();
    }
}

internal static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };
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
                throw new ArgumentException($"usage: TempoBench --library DIR [--truth FILE.csv] [--out FILE.json] (at '{args[i]}')");
            a._values[args[i][2..]] = args[++i];
        }
        return a;
    }

    public string? TryGet(string key) => _values.TryGetValue(key, out var v) ? v : null;

    public string Required(string key) => TryGet(key) ?? throw new ArgumentException($"--{key} is required");
}
