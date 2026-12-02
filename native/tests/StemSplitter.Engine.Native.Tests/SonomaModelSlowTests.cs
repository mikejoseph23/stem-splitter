#pragma warning disable xUnit1051 // long GPU tests: responsiveness to a cancelled run is not worth a token on every call
using System.Diagnostics;
using System.Text.Json;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Tests;
using StemSplitter.Tests;

namespace StemSplitter.Engine.Native.Tests;

/// <summary>
/// Slow lane (M23): the macOS 14 (Sonoma) export, an iOS 17 opset ML Program, next to the macOS 15 one. Both are
/// installed from the test-data manifest, which holds one <c>htdemucs</c> entry per macOS range, through stores that
/// pretend to be macOS 14.2 and 15.7; each picks its own package. Then the generated golden clips run through both:
/// each against the Python reference, and the Sonoma output against the macOS 15 output; and the product's benchmark
/// runs on each for the speed difference. No Sonoma machine is available, so this runs the Sonoma package on this Mac.
/// </summary>
[Slow]
[Collection("coreml-gpu")]
public class SonomaModelSlowTests(ITestOutputHelper output) : IAsyncLifetime
{
    private const double MinSnrDb = 40;
    private readonly string _temp = Directory.CreateTempSubdirectory("stem-sonoma-slow").FullName;

    public async ValueTask InitializeAsync()
    {
        await NativeTestModel.EnsureExportedAsync();
        await NativeTestModel.EnsureExportedAsync(macOS: 14);
    }

    public ValueTask DisposeAsync()
    {
        try { Directory.Delete(_temp, recursive: true); }
        catch (IOException) { }
        return ValueTask.CompletedTask;
    }

    private void Say(string line)
    {
        Console.WriteLine(line);
        output.WriteLine(line);
    }

    private sealed class Paths(string root) : IAppPaths
    {
        public string LibraryRoot => Path.Combine(root, "library");
        public string DataRoot => Path.Combine(root, "data");
        public string ModelsRoot => Path.Combine(DataRoot, "models");
        public string LogsRoot => Path.Combine(DataRoot, "logs");
        public string SettingsFile => Path.Combine(DataRoot, "settings.json");
        public string ControlEndpoint => Path.Combine(DataRoot, "ctl.sock");
        public string RecordingsRoot => Path.Combine(root, "recordings");
    }

    /// <summary>A store that sees the manifest as <paramref name="macOS"/> would, with the test-data manifest copied in.</summary>
    private async Task<(ModelStore Store, WindowModelRegistry Registry)> MacAsync(string name, Version macOS)
    {
        var paths = new Paths(Path.Combine(_temp, name));
        Directory.CreateDirectory(paths.ModelsRoot);
        File.Copy(Path.Combine(NativeTestModel.ExportDataRoot, "models", "manifest.json"), Path.Combine(paths.ModelsRoot, "manifest.json"));
        var store = new ModelStore(paths, new ModelStoreOptions { MacOSVersion = macOS });
        await store.InstallAsync(DefaultManifest.DefaultModelId);
        return (store, new WindowModelRegistry(store, [new NativeWindowModelFactory()]));
    }

    private static IEnumerable<(string Name, AudioBuffer Mix, float[] Stems, int ChunkSamples)> Clips()
    {
        string dir = GoldenFiles.Dir("generated");
        var files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.json").Order(StringComparer.Ordinal).ToArray() : [];
        if (files.Length == 0) Assert.Fail($"No generated clips in {dir}. Run: .venv/bin/python scripts/make_golden.py --model");
        foreach (string file in files)
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
            var c = doc.RootElement;
            int n = c.GetProperty("num_samples").GetInt32();
            yield return (c.GetProperty("name").GetString()!,
                new AudioBuffer(GoldenFiles.Floats("generated", c.GetProperty("mix").GetString()!), 2, n),
                GoldenFiles.Floats("generated", c.GetProperty("stems").GetString()!),
                c.GetProperty("chunk_samples").GetInt32());
        }
    }

    private static float[] Separate(ISeparator separator, AudioBuffer mix, int chunkSamples)
    {
        var track = separator.Prepare(mix);
        var plan = new ChunkPlan(mix.Length, chunkSamples);
        long n = plan.NumSamples;
        int rows = separator.Sources.Count * 2;
        var all = new float[rows * n];
        for (int index = 0; index < plan.NumChunks; index++)
        {
            var (start, end) = plan.Bounds(index);
            int len = (int)(end - start);
            var dest = new float[rows * len];
            separator.SeparateChunk(track, plan, index, dest);
            for (int row = 0; row < rows; row++) dest.AsSpan(row * len, len).CopyTo(all.AsSpan((int)(row * n + start), len));
        }
        return all;
    }

    /// <summary>Per-stem SNR of <paramref name="got"/> against <paramref name="want"/>, in dB.</summary>
    private static double[] Snr(float[] want, float[] got, int stems, long n)
    {
        var result = new double[stems];
        for (int s = 0; s < stems; s++)
        {
            double signal = 0, noise = 0;
            for (long i = 2 * s * n; i < 2 * (s + 1) * n; i++)
            {
                double d = want[i] - got[i];
                signal += (double)want[i] * want[i];
                noise += d * d;
            }
            result[s] = noise == 0 ? double.PositiveInfinity : 10 * Math.Log10(signal / noise);
        }
        return result;
    }

    [Fact]
    public async Task The_sonoma_model_matches_the_macOS_15_model_and_python_and_is_benchmarked_beside_it()
    {
        var (sonomaStore, sonoma) = await MacAsync("sonoma", new Version(14, 2));
        var (sequoiaStore, sequoia) = await MacAsync("sequoia", new Version(15, 7, 4));
        using var s1 = sonomaStore;
        using var s2 = sequoiaStore;

        var sonomaEntry = Assert.Single((await sonomaStore.LoadManifestAsync()).Manifest.Models);
        var sequoiaEntry = Assert.Single((await sequoiaStore.LoadManifestAsync()).Manifest.Models);
        Assert.Equal("htdemucs.macos14.net.mlpackage", sonomaEntry.Files[0].Name);
        Assert.Equal("htdemucs.net.mlpackage", sequoiaEntry.Files[0].Name);
        // Each Mac downloads only its own package.
        Assert.False(Directory.Exists(Path.Combine(_temp, "sonoma", "data", "models", "htdemucs", "htdemucs.net.mlpackage")));
        Assert.False(Directory.Exists(Path.Combine(_temp, "sequoia", "data", "models", "htdemucs", "htdemucs.macos14.net.mlpackage")));

        using var m14 = await sonoma.CreateAsync(DefaultManifest.DefaultModelId);
        using var m15 = await sequoia.CreateAsync(DefaultManifest.DefaultModelId);
        var g14 = new GridSeparator(m14);
        var g15 = new GridSeparator(m15);

        double worstVsPython = double.PositiveInfinity, worstVs15 = double.PositiveInfinity;
        foreach (var clip in Clips())
        {
            var out14 = Separate(g14, clip.Mix, clip.ChunkSamples);
            var out15 = Separate(g15, clip.Mix, clip.ChunkSamples);
            var vsPython = Snr(clip.Stems, out14, g14.Sources.Count, clip.Mix.Length);
            var vs15 = Snr(out15, out14, g14.Sources.Count, clip.Mix.Length);
            var py15 = Snr(clip.Stems, out15, g15.Sources.Count, clip.Mix.Length);
            Say($"SONOMA {clip.Name}: vs macOS 15 model {string.Join(", ", vs15.Select(x => x.ToString("0.0")))} dB; " +
                $"vs Python {string.Join(", ", vsPython.Select(x => x.ToString("0.0")))} dB (macOS 15 model vs Python {string.Join(", ", py15.Select(x => x.ToString("0.0")))})");
            worstVsPython = Math.Min(worstVsPython, vsPython.Min());
            worstVs15 = Math.Min(worstVs15, vs15.Min());
        }
        Say($"SONOMA worst stem: {worstVs15:0.0} dB against the macOS 15 model, {worstVsPython:0.0} dB against Python");
        Assert.True(worstVsPython >= MinSnrDb, $"the Sonoma model scores {worstVsPython:0.0} dB against Python (gate {MinSnrDb})");

        // Speed: the product's benchmark on each, two runs each, alternating.
        var clock = new SystemClock();
        var machine = new FixedMachine();
        foreach (int round in new[] { 1, 2 })
        {
            foreach (var (name, model) in new[] { ("macOS 14 model", m14), ("macOS 15 model", m15) })
            {
                var r = await new BenchmarkRunner(sonoma, machine, clock).RunAsync(model, 0);
                Say($"SONOMA BENCH round {round}, {name}: {r.RealtimeFactor:0.0}x, warm 10 s chunk {r.WarmChunkSeconds:0.000} s, window p50 / p99 {r.WindowP50Seconds:0.000} / {r.WindowP99Seconds:0.000} s");
            }
        }
    }

    private sealed class FixedMachine : IMachineInfoProvider
    {
        public Task<MachineInfo> GetAsync(CancellationToken ct = default) =>
            Task.FromResult(new MachineInfo("test", Environment.ProcessorCount, 1L << 30, "test", "macOS", "arm64"));
    }
}
