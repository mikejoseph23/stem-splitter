// Model template spike: fill the weightless htdemucs Core ML template from the official checkpoint, in C# with the
// BCL only (System.IO.Compression for the zip, System.Half for float16, System.Text.Json for the mapping).
//
//   native/dotnet.sh run --project native/spikes/model-template/CSharpFill -- TEMPLATE MAPPING CHECKPOINT OUT
//
// TEMPLATE and MAPPING come from make_template.py. OUT is a copy of TEMPLATE with every mapped region written.
// The unpickler is only a cross-check here: it reads the state dict's keys and checks that every mapped key sits in
// the storage entry the mapping names. The fill itself needs the zip alone, since the checkpoint's SHA-256 pins
// which entry holds which tensor.

using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

if (args.Length != 4)
{
    Console.Error.WriteLine("usage: CSharpFill TEMPLATE MAPPING CHECKPOINT OUT");
    return 2;
}
var (template, mappingPath, checkpoint, outDir) = (args[0], args[1], args[2], args[3]);
var sw = Stopwatch.StartNew();
using var mapping = JsonDocument.Parse(File.ReadAllBytes(mappingPath));
var root = mapping.RootElement;

string expected = root.GetProperty("checkpoint").GetProperty("sha256").GetString()!;
string actual;
using (var f = File.OpenRead(checkpoint)) actual = Convert.ToHexStringLower(SHA256.HashData(f));
if (actual != expected) { Console.Error.WriteLine($"checkpoint SHA-256 {actual} is not {expected}"); return 1; }

using var zip = ZipFile.OpenRead(checkpoint);
byte[] Entry(string name)
{
    using var s = zip.GetEntry(name)!.Open();
    using var ms = new MemoryStream();
    s.CopyTo(ms);
    return ms.ToArray();
}

// Cross-check with the unpickler: key -> storage entry.
string prefix = zip.Entries[0].FullName.Split('/')[0];
var package = (Dictionary<object, object?>)MiniUnpickler.Load(Entry($"{prefix}/data.pkl"))!;
var state = (Dictionary<object, object?>)package["state"]!;
var storageOf = state.ToDictionary(kv => (string)kv.Key, kv => (TensorRef)kv.Value!);
Console.WriteLine($"unpickled {storageOf.Count} tensors, dtypes {string.Join(",", storageOf.Values.Select(t => t.StorageType).Distinct())}");

if (Directory.Exists(outDir)) Directory.Delete(outDir, recursive: true);
CopyDir(template, outDir);
string data = Path.Combine(outDir, "Data", "com.apple.CoreML");
var files = new Dictionary<string, byte[]>
{
    ["weight.bin"] = File.ReadAllBytes(Path.Combine(data, "weights", "weight.bin")),
    ["model.mlmodel"] = File.ReadAllBytes(Path.Combine(data, "model.mlmodel")),
};

var halves = new Dictionary<string, float[]>();
int regions = 0;
foreach (var r in root.GetProperty("regions").EnumerateArray())
{
    string storage = r.GetProperty("storage").GetString()!;
    string key = r.GetProperty("key").GetString()!;
    if ($"{prefix}/data/{storageOf[key].StorageKey}" != storage || storageOf[key].Offset != 0)
        throw new InvalidDataException($"{key}: the unpickler puts it in {storageOf[key].StorageKey}, the mapping in {storage}");
    if (!halves.TryGetValue(storage, out var src))
    {
        byte[] raw = Entry(storage);
        src = new float[raw.Length / 2];
        for (int i = 0; i < src.Length; i++)
            src[i] = (float)BitConverter.UInt16BitsToHalf(BitConverter.ToUInt16(raw, 2 * i)); // exact widening
        halves[storage] = src;
    }
    var g = r.GetProperty("gather");
    int[] shape = g.GetProperty("shape").EnumerateArray().Select(e => e.GetInt32()).ToArray();
    long[] strides = g.GetProperty("strides").EnumerateArray().Select(e => e.GetInt64()).ToArray();
    long baseIndex = g.GetProperty("base").GetInt64();
    float[] muls = r.GetProperty("ops").EnumerateArray().Select(o => (float)o[1].GetDouble()).ToArray();
    int count = r.GetProperty("count").GetInt32();
    var target = files[r.GetProperty("file").GetString()!].AsSpan(r.GetProperty("offset").GetInt32(), 4 * count);

    var idx = new int[shape.Length];
    for (int n = 0; n < count; n++)
    {
        long s = baseIndex;
        for (int a = 0; a < shape.Length; a++) s += idx[a] * strides[a];
        float v = src[s];
        foreach (float m in muls) v *= m; // float32, in the folded order
        BitConverter.TryWriteBytes(target.Slice(4 * n, 4), v);
        for (int a = shape.Length - 1; a >= 0 && ++idx[a] == shape[a]; a--) idx[a] = 0;
    }
    regions++;
}
File.WriteAllBytes(Path.Combine(data, "weights", "weight.bin"), files["weight.bin"]);
File.WriteAllBytes(Path.Combine(data, "model.mlmodel"), files["model.mlmodel"]);
Console.WriteLine($"filled {regions} regions in {sw.Elapsed.TotalSeconds:F2} s");
Console.WriteLine($"weight.bin    {Convert.ToHexStringLower(SHA256.HashData(files["weight.bin"]))}");
Console.WriteLine($"model.mlmodel {Convert.ToHexStringLower(SHA256.HashData(files["model.mlmodel"]))}");
return 0;

static void CopyDir(string from, string to)
{
    Directory.CreateDirectory(to);
    foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
    foreach (var d in Directory.GetDirectories(from)) CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
}
