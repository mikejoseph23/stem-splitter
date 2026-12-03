// D12 engine spike harness: route 2 (htdemucs.net.onnx on ONNX Runtime, STFT, grid and
// normalization in C#) on DirectML or the CPU provider. Reports speed, memory, SNR against the
// Python reference set (native/spikes/engine/make_reference.py) and repeatability.
//
//   Harness --ref DIR --model htdemucs.net.onnx --provider cpu|dml [--dml-device N] [--threads N]
//           [--repeat N] [--contend N] [--clips a,b] [--skip-speed] [--skip-quality] [--no-whole]
//           [--warm N] [--ep key=value,...] [--json out.json]
//   Harness --burn SECONDS ...   load and run windows flat out (contention from another process)
//
// --contend N runs N more sessions on the same provider, each in its own thread, running the
// network flat out while the repeat test runs.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Harness;

var opt = Args.Parse(args);
string refDir = opt.Get("ref", "ref");
string modelPath = opt.Get("model", "models/htdemucs.net.onnx");
var cfg = new OrtConfig(opt.Get("provider", "cpu"), int.Parse(opt.Get("threads", "0")),
    int.Parse(opt.Get("dml-device", "0")), opt.Get("ep", ""), opt.Get("opt", "all"), opt.Get("dml-opts", ""));
int warmCount = int.Parse(opt.Get("warm", "5"));

var result = new JsonObject
{
    ["route"] = "ort-net", ["provider"] = cfg.Provider, ["threads"] = cfg.Threads,
    ["dml_device"] = cfg.Provider == "dml" ? cfg.DmlDevice : null, ["ep"] = cfg.Extra,
    ["opt"] = cfg.Opt, ["dml_opts"] = cfg.DmlOptions,
    ["os"] = RuntimeInformation.OSDescription, ["arch"] = RuntimeInformation.OSArchitecture.ToString(),
    ["cores"] = Environment.ProcessorCount,
    ["ort"] = typeof(Microsoft.ML.OnnxRuntime.InferenceSession).Assembly.GetName().Version?.ToString(),
};

if (opt.Has("burn"))
{
    double secs = double.Parse(opt.Get("burn", "60"));
    using var bm = new OrtNetModel(modelPath, cfg);
    var x = new float[2 * Grid.Seg];
    var rng = new Random(1);
    for (int i = 0; i < x.Length; i++) x[i] = (float)(rng.NextDouble() * 2 - 1);
    var y = new float[bm.Sources * 2 * Grid.Seg];
    var bsw = Stopwatch.StartNew();
    int runs = 0;
    while (bsw.Elapsed.TotalSeconds < secs) { bm.Infer(x, y); runs++; }
    Console.WriteLine($"burn {bm.Name}: {runs} windows in {bsw.Elapsed.TotalSeconds:F1} s");
    return;
}

if (opt.Has("diff"))
{
    // Runs the reference window through this provider and through the CPU provider and compares
    // every graph output (use a model with intermediate outputs added to find where they part).
    Diff.Run(modelPath, cfg, Path.Combine(refDir, "window.in.f32"));
    return;
}

var index = JsonNode.Parse(File.ReadAllText(Path.Combine(refDir, "index.json")))!;
var sw = Stopwatch.StartNew();
var model = new OrtNetModel(modelPath, cfg);
double load = sw.Elapsed.TotalSeconds;
result["name"] = model.Name;
result["load_s"] = Math.Round(load, 3);
Console.WriteLine($"== {model.Name}  ({modelPath})  {RuntimeInformation.OSDescription}, {Environment.ProcessorCount} logical cores");
Console.WriteLine($"load             {load:F2} s");

const int Sr = 44100, Chunk = 10 * Sr;
if (!opt.Has("skip-speed"))
{
    var whole = index["whole"]!;
    int n = (int)whole["samples"]!;
    var wav = ReadF32(Path.Combine(refDir, $"{whole["name"]}.mix.f32"), 2 * n);
    var (mix, _, _) = Grid.Normalize(wav, n);
    wav = null;
    var dest = new float[model.Sources * 2 * Chunk];
    int numChunks = (n + Chunk - 1) / Chunk;
    (int s, int e) Bounds(int k) => (k * Chunk, Math.Min((k + 1) * Chunk, n));

    var (cs, ce) = Bounds(3);
    sw.Restart();
    int cw = Grid.RunChunk(model, mix, n, cs, ce, dest);
    double cold = sw.Elapsed.TotalSeconds;
    Console.WriteLine($"cold chunk       {cold:F3} s   (chunk 3, {cw} windows; load + cold = {load + cold:F2} s)");
    var warm = new List<double>();
    foreach (int k in new[] { 7, 12, 18, 24, 29, 9, 15 }.Take(warmCount))
    {
        var (s, e) = Bounds(Math.Min(k, numChunks - 2));
        sw.Restart();
        Grid.RunChunk(model, mix, n, s, e, dest);
        warm.Add(sw.Elapsed.TotalSeconds);
    }
    double warmMed = Median(warm);
    Console.WriteLine($"warm chunk       {warmMed:F3} s   (median of {warm.Count}: {string.Join(", ", warm.Select(v => v.ToString("F3")))})");
    result["cold_chunk_s"] = Math.Round(cold, 3);
    result["startup_s"] = Math.Round(load + cold, 3);
    result["warm_chunk_s"] = Math.Round(warmMed, 3);
    result["warm_chunk_s_all"] = new JsonArray(warm.Select(v => (JsonNode)Math.Round(v, 3)).ToArray());
    if (opt.Has("no-whole"))
    {
        double est = warmMed / 3 * 58;
        Console.WriteLine($"whole file       not run; estimate {n / (double)Sr / est:F2}x realtime");
        result["realtime_factor_estimate"] = Math.Round(n / (double)Sr / est, 2);
    }
    else
    {
        var all = new float[model.Sources * 2 * n];
        model.StftSeconds = model.NetSeconds = model.IstftSeconds = 0;
        sw.Restart();
        int ww = Grid.RunChunk(model, mix, n, 0, n, all);
        double wholeS = sw.Elapsed.TotalSeconds;
        double rtf = n / (double)Sr / wholeS;
        Console.WriteLine($"whole file       {wholeS:F2} s  -> {rtf:F2}x realtime  ({n / (double)Sr:F1} s audio, {ww} windows, {wholeS / ww:F3} s/window)");
        Console.WriteLine($"  split          stft {model.StftSeconds:F2} s, network {model.NetSeconds:F2} s, istft+add {model.IstftSeconds:F2} s");
        result["whole_file_s"] = Math.Round(wholeS, 2);
        result["realtime_factor"] = Math.Round(rtf, 2);
        result["windows"] = ww;
        result["s_per_window"] = Math.Round(wholeS / ww, 4);
        result["split_s"] = new JsonObject { ["stft"] = Math.Round(model.StftSeconds, 2), ["network"] = Math.Round(model.NetSeconds, 2), ["istft"] = Math.Round(model.IstftSeconds, 2) };
    }
}

if (!opt.Has("skip-quality"))
{
    var win = ReadF32(Path.Combine(refDir, "window.in.f32"), 2 * Grid.Seg);
    var winRef = ReadF32(Path.Combine(refDir, "window.out.f32"), model.Sources * 2 * Grid.Seg);
    var winOut = new float[winRef.Length];
    model.Infer(win, winOut);
    double winSnr = Snr(winRef, 0, winOut, 0, winRef.Length);
    Console.WriteLine($"window parity    {winSnr:F1} dB (raw model window vs Python, all stems)");
    result["window_snr_db"] = Math.Round(winSnr, 1);

    int repeat = int.Parse(opt.Get("repeat", "0"));
    if (repeat > 0)
    {
        int contend = int.Parse(opt.Get("contend", "0"));
        using var stop = new CancellationTokenSource();
        var busy = new List<Thread>();
        int contendRuns = 0;
        using var ready = new CountdownEvent(contend);
        for (int t = 0; t < contend; t++)
        {
            var th = new Thread(() =>
            {
                using var m2 = new OrtNetModel(modelPath, cfg);
                var y = new float[m2.Sources * 2 * Grid.Seg];
                m2.Infer(win, y);
                ready.Signal();
                while (!stop.IsCancellationRequested) { m2.RunNetwork(); Interlocked.Increment(ref contendRuns); }
            }) { IsBackground = true };
            th.Start();
            busy.Add(th);
        }
        if (contend > 0) { ready.Wait(); Console.WriteLine($"contention       {contend} more session(s) running the network flat out"); }

        var again = new float[winRef.Length];
        int differ = 0;
        double worstRep = double.PositiveInfinity, maxDiff = 0;
        for (int r = 0; r < repeat; r++)
        {
            model.Infer(win, again);
            if (!again.AsSpan().SequenceEqual(winOut))
            {
                differ++;
                for (int i = 0; i < again.Length; i++) maxDiff = Math.Max(maxDiff, Math.Abs(again[i] - winOut[i]));
            }
            worstRep = Math.Min(worstRep, Snr(winRef, 0, again, 0, winRef.Length));
        }
        stop.Cancel();
        foreach (var th in busy) th.Join();
        Console.WriteLine($"repeat           {differ} of {repeat} runs differ from the first (max |diff| {maxDiff:G3}); worst {worstRep:F1} dB" +
                          (contend > 0 ? $"; contention ran {contendRuns} windows" : ""));
        result["repeat"] = repeat;
        result["repeat_contend"] = contend;
        result["repeat_differ"] = differ;
        result["repeat_max_diff"] = maxDiff;
        result["repeat_worst_snr_db"] = Math.Round(worstRep, 1);
    }

    var sources = index["sources"]!.AsArray().Select(s => (string)s!).ToArray();
    var only = opt.Get("clips", "").Split(',', StringSplitOptions.RemoveEmptyEntries);
    var q = new JsonObject();
    double worst = double.PositiveInfinity;
    foreach (var clip in index["clips"]!.AsArray())
    {
        string name = (string)clip!["name"]!;
        if (opt.Has("skip-clips") || (only.Length > 0 && !only.Contains(name))) continue;
        int n = (int)clip["samples"]!;
        var wav = ReadF32(Path.Combine(refDir, $"{name}.mix.f32"), 2 * n);
        var refStems = ReadF32(Path.Combine(refDir, $"{name}.stems.f32"), model.Sources * 2 * n);
        var (mix, mean, std) = Grid.Normalize(wav, n);
        var stems = new float[model.Sources * 2 * n];
        Grid.RunChunk(model, mix, n, 0, n, stems);
        Grid.Denormalize(stems, mean, std);
        var row = new JsonObject();
        var parts = new List<string>();
        for (int s = 0; s < model.Sources; s++)
        {
            double db = Snr(refStems, s * 2 * n, stems, s * 2 * n, 2 * n);
            worst = Math.Min(worst, db);
            row[sources[s]] = Math.Round(db, 1);
            parts.Add($"{sources[s]} {db:F1}");
        }
        q[name] = row;
        Console.WriteLine($"SNR {name,-12} {string.Join(", ", parts)} dB");
    }
    result["snr_db"] = q;
    if (double.IsFinite(worst)) result["worst_snr_db"] = Math.Round(worst, 1);
}

long peak = Process.GetCurrentProcess().PeakWorkingSet64;
result["peak_working_set_mb"] = Math.Round(peak / 1048576.0, 0);
Console.WriteLine($"peak working set {peak / 1048576.0:F0} MB");
model.Dispose();
string json = result.ToJsonString();
Console.WriteLine("RESULT " + json);
if (opt.Get("json", "") is { Length: > 0 } jp) File.WriteAllText(jp, json);

static float[] ReadF32(string path, int count)
{
    var bytes = File.ReadAllBytes(path);
    if (bytes.Length != count * 4) throw new InvalidDataException($"{path}: {bytes.Length} bytes, expected {count * 4}");
    var f = new float[count];
    Buffer.BlockCopy(bytes, 0, f, 0, bytes.Length);
    return f;
}

static double Snr(float[] r, int ro, float[] e, int eo, int len)
{
    double sig = 0, err = 0;
    for (int i = 0; i < len; i++)
    {
        double a = r[ro + i], d = a - e[eo + i];
        sig += a * a; err += d * d;
    }
    return err == 0 ? double.PositiveInfinity : 10 * Math.Log10(sig / err);
}

static double Median(List<double> v)
{
    var s = v.OrderBy(x => x).ToArray();
    return s.Length % 2 == 1 ? s[s.Length / 2] : (s[s.Length / 2 - 1] + s[s.Length / 2]) / 2;
}

sealed class Args
{
    readonly Dictionary<string, string> _v = new();
    public static Args Parse(string[] a)
    {
        var r = new Args();
        for (int i = 0; i < a.Length; i++)
        {
            if (!a[i].StartsWith("--")) throw new ArgumentException($"unexpected {a[i]}");
            string k = a[i][2..];
            if (i + 1 < a.Length && !a[i + 1].StartsWith("--")) r._v[k] = a[++i]; else r._v[k] = "";
        }
        return r;
    }
    public string Get(string k, string d) => _v.TryGetValue(k, out var v) ? v : d;
    public bool Has(string k) => _v.ContainsKey(k);
}
