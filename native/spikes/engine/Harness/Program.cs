// M1 engine spike harness: loads a candidate htdemucs window model, runs the contract's
// window grid over decoded audio and reports speed, memory and SNR against the Python
// reference set (native/spikes/engine/make_reference.py).
//
//   /usr/local/share/dotnet/dotnet run -c Release --project native/spikes/engine/Harness -- \
//       --route ort-net --model native/spikes/engine/models/htdemucs.net.onnx \
//       --provider coreml --units CPUAndGPU [--fresh-cache] [--threads N] [--json out.json]
//   Routes: ort-full (1), ort-net (2), coreml-direct (3, needs coreml-shim/build.sh). Other flags:
//   --skip-speed --skip-quality --skip-clips --no-whole --warm N --repeat N --ep K=V,... --cache DIR

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Harness;

var opt = Args.Parse(args);
string refDir = opt.Get("ref", "native/spikes/engine/ref");
string route = opt.Get("route", "ort-net");
string modelPath = opt.Get("model", route switch
{
    "ort-full" => "native/spikes/engine/models/htdemucs.full.onnx",
    "coreml-direct" => "native/spikes/engine/models/htdemucs.net.mlpackage",
    _ => "native/spikes/engine/models/htdemucs.net.onnx",
});
string provider = opt.Get("provider", "cpu");
string units = opt.Get("units", "CPUAndGPU");
int threads = int.Parse(opt.Get("threads", "0"));
string cache = opt.Get("cache", Path.Combine(Path.GetDirectoryName(modelPath)!, $"coreml-cache-{route}-{units}"));
bool fresh = opt.Has("fresh-cache");
int warmCount = int.Parse(opt.Get("warm", "5"));

var result = new JsonObject
{
    ["route"] = route, ["model"] = modelPath, ["provider"] = provider,
    ["units"] = provider == "coreml" ? units : null, ["threads"] = threads,
    ["fresh_cache"] = fresh,
};

// Route 3 compiles the .mlpackage into an .mlmodelc once; that folder is its cache.
if (route == "coreml-direct") cache = opt.Get("cache", Path.ChangeExtension(modelPath, ".mlmodelc"));
if (fresh && Directory.Exists(cache)) Directory.Delete(cache, recursive: true);
string ep = opt.Get("ep", "");
result["ep_options"] = ep;
var cfg = new OrtConfig(provider, units, Path.GetFullPath(cache), threads, ep);

var index = JsonNode.Parse(File.ReadAllText(Path.Combine(refDir, "index.json")))!;
var sw = Stopwatch.StartNew();
IWindowModel model = route switch
{
    "ort-full" => new OrtFullModel(modelPath, cfg),
    "ort-net" => new OrtNetModel(modelPath, cfg),
    "coreml-direct" => new CoreMLModel(modelPath, units, Path.GetFullPath(cache)),
    _ => throw new ArgumentException($"unknown route {route}"),
};
double load = sw.Elapsed.TotalSeconds;
result["name"] = model.Name;
if (route == "coreml-direct") { result["provider"] = "coreml-direct"; result["units"] = units; }
result["load_s"] = Math.Round(load, 3);
Console.WriteLine($"== {model.Name}  ({modelPath})");
Console.WriteLine($"load             {load:F2} s{(fresh ? "  (fresh cache: includes first-ever compile)" : "")}");
if (model is CoreMLModel cm && cm.CompileSeconds > 0)
{
    Console.WriteLine($"  compile        {cm.CompileSeconds:F2} s (.mlpackage -> .mlmodelc, part of load)");
    result["compile_s"] = Math.Round(cm.CompileSeconds, 3);
}

const int Sr = 44100, Chunk = 10 * Sr;
if (!opt.Has("skip-speed"))
{
    var whole = index["whole"]!;
    int n = (int)whole["samples"]!;
    var wav = ReadF32(Path.Combine(refDir, $"{whole["name"]}.mix.f32"), 2 * n);
    var (mix, _, _) = Grid.Normalize(wav, n);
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
        // Too slow to run whole: estimate from the warm chunks (3 windows each) and 58 windows.
        double est = warmMed / 3 * 58;
        Console.WriteLine($"whole file       not run; estimate {est:F0} s -> {n / (double)Sr / est:F2}x realtime");
        result["realtime_factor_estimate"] = Math.Round(n / (double)Sr / est, 2);
    }
    else
    {
    var all = new float[model.Sources * 2 * n];
    if (model is OrtNetModel net0) { net0.StftSeconds = net0.NetSeconds = net0.IstftSeconds = 0; }
    if (model is CoreMLModel cm0) { cm0.StftSeconds = cm0.NetSeconds = cm0.IstftSeconds = 0; }
    sw.Restart();
    int ww = Grid.RunChunk(model, mix, n, 0, n, all);
    double wholeS = sw.Elapsed.TotalSeconds;
    double rtf = n / (double)Sr / wholeS;
    Console.WriteLine($"whole file       {wholeS:F2} s  -> {rtf:F2}x realtime  ({n / (double)Sr:F1} s audio, {ww} windows, {wholeS / ww:F3} s/window)");
    if (model is OrtNetModel net)
        Console.WriteLine($"  split          stft {net.StftSeconds:F2} s, network {net.NetSeconds:F2} s, istft+add {net.IstftSeconds:F2} s");
    if (model is CoreMLModel cm1)
        Console.WriteLine($"  split          stft {cm1.StftSeconds:F2} s, network {cm1.NetSeconds:F2} s, istft+add {cm1.IstftSeconds:F2} s");
    result["whole_file_s"] = Math.Round(wholeS, 2);
    result["realtime_factor"] = Math.Round(rtf, 2);
    result["windows"] = ww;
    result["s_per_window"] = Math.Round(wholeS / ww, 4);
    }
}

if (!opt.Has("skip-quality"))
{
    // Raw window parity first (model only, no grid).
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
        // Determinism check: the same window again and again must give the same output.
        var again = new float[winRef.Length];
        int differ = 0;
        double worstRep = double.PositiveInfinity;
        for (int r = 0; r < repeat; r++)
        {
            model.Infer(win, again);
            if (!again.AsSpan().SequenceEqual(winOut))
            {
                differ++;
                // Where does it differ? Per stem: max |diff|, count over 1e-3, first and last index.
                var parts = new List<string>();
                for (int s = 0; s < model.Sources; s++)
                {
                    double mx = 0; int cnt = 0, lo = -1, hi = -1;
                    for (int i = 0; i < 2 * Grid.Seg; i++)
                    {
                        double d = Math.Abs(again[s * 2 * Grid.Seg + i] - winOut[s * 2 * Grid.Seg + i]);
                        mx = Math.Max(mx, d);
                        if (d > 1e-3) { cnt++; if (lo < 0) lo = i; hi = i; }
                    }
                    parts.Add($"s{s} max {mx:G3} n>{cnt} [{lo},{hi}]");
                }
                Console.WriteLine($"  run {r}: " + string.Join("; ", parts));
            }
            worstRep = Math.Min(worstRep, Snr(winRef, 0, again, 0, winRef.Length));
        }
        Console.WriteLine($"repeat           {differ} of {repeat} runs differ from the first; worst {worstRep:F1} dB");
        result["repeat_differ"] = differ;
        result["repeat_worst_snr_db"] = Math.Round(worstRep, 1);
    }

    var sources = index["sources"]!.AsArray().Select(s => (string)s!).ToArray();
    var q = new JsonObject();
    double worst = double.PositiveInfinity;
    foreach (var clip in opt.Has("skip-clips") ? new JsonArray() : index["clips"]!.AsArray())
    {
        string name = (string)clip!["name"]!;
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

long rss = PeakRss();
result["peak_rss_mb"] = Math.Round(rss / 1048576.0, 0);
Console.WriteLine($"peak RSS         {rss / 1048576.0:F0} MB");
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

static long PeakRss()
{
    // struct rusage: two timevals (16 bytes each) then longs; ru_maxrss is bytes on macOS.
    var buf = new long[18];
    return Native.getrusage(0, buf) == 0 ? buf[4] : -1;
}

static class Native
{
    [DllImport("libc")] public static extern int getrusage(int who, long[] usage);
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
