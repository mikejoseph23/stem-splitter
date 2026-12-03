#pragma warning disable xUnit1051 // long GPU tests: responsiveness to a cancelled run is not worth a token on every call
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Tests;
using StemSplitter.Tests;

namespace StemSplitter.Engine.Native.Tests;

/// <summary>
/// One model delivery, the way a user's Mac does it: a fresh temp data root, the first-run manifest the app writes (the
/// real pins in <see cref="DefaultManifest"/>), the weightless templates from <c>native/artifacts/model-templates/</c>
/// laid out as the app bundle does, the user's yes recorded, and Meta's real checkpoint downloaded from Meta's server.
/// Disk and memory are sampled while the install runs.
/// </summary>
internal sealed class ModelDelivery : IDisposable
{
    private const string TemplatesHelp =
        "The weightless templates are missing or changed. Build them once (about a minute per target):\n" +
        "  native/spikes/engine/.venv-export/bin/python scripts/make_template.py --out native/artifacts/model-templates";

    private readonly TempPaths _paths = new();

    public ModelDelivery(Version? macOS, bool keepCheckpoint = true, PlatformKind platform = PlatformKind.MacOS)
    {
        string templates = Path.Combine(NativeTestModel.NativeDir, "artifacts", "model-templates");
        string bundle = Path.Combine(_paths.Root, "Resources");
        Directory.CreateDirectory(Path.Combine(bundle, DefaultManifest.TemplatesFolder));
        foreach (var package in DefaultManifest.PackagesFor(platform))
        {
            foreach (string file in new[] { package.TemplateFile, package.MappingFile })
            {
                string source = Path.Combine(templates, file);
                if (!File.Exists(source)) Assert.Fail($"{file} is not in {templates}.\n{TemplatesHelp}");
                File.Copy(source, Path.Combine(bundle, DefaultManifest.TemplatesFolder, file));
            }
        }

        Store = new ModelStore(_paths, new ModelStoreOptions { BundleRoot = bundle, MacOSVersion = macOS, Platform = platform, KeepCheckpoint = keepCheckpoint });
        Consent = new ModelConsentStore(_paths, new SystemClock());
        Registry = new WindowModelRegistry(Store, [new NativeWindowModelFactory()]);
    }

    public ModelStore Store { get; }
    public ModelConsentStore Consent { get; }
    public WindowModelRegistry Registry { get; }
    public string DataRoot => _paths.DataRoot;
    public string ModelDir => Store.ModelDirectory(DefaultManifest.DefaultModelId);

    public double InstallSeconds { get; private set; }
    public long PeakDiskBytes { get; private set; }
    public long PeakWorkingSetGrowthBytes { get; private set; }

    /// <summary>The entry this Mac is offered, with its single built file.</summary>
    public async Task<(ModelEntry Entry, ModelFileEntry File, ModelBuildSpec Build)> EntryAsync()
    {
        var entry = Assert.Single((await Store.LoadManifestAsync()).Manifest.Models);
        var file = Assert.Single(entry.Files);
        return (entry, file, file.Build ?? throw new InvalidOperationException("the default entry is not a build entry"));
    }

    /// <summary>Installs the default model with the yes recorded, sampling the data root's size and this process's memory.</summary>
    public async Task InstallAsync()
    {
        await Consent.RecordAsync("slow test");
        using var process = Process.GetCurrentProcess();
        process.Refresh();
        long startSet = process.WorkingSet64;
        using var stop = new CancellationTokenSource();
        var sampler = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                PeakDiskBytes = Math.Max(PeakDiskBytes, FolderBytes(DataRoot));
                process.Refresh();
                PeakWorkingSetGrowthBytes = Math.Max(PeakWorkingSetGrowthBytes, process.WorkingSet64 - startSet);
                try { await Task.Delay(20, stop.Token); } catch (OperationCanceledException) { }
            }
        });
        var watch = Stopwatch.StartNew();
        try { await Store.InstallAsync(DefaultManifest.DefaultModelId); }
        finally
        {
            InstallSeconds = watch.Elapsed.TotalSeconds;
            await stop.CancelAsync();
            await sampler;
        }
        PeakDiskBytes = Math.Max(PeakDiskBytes, FolderBytes(DataRoot));
    }

    public static long FolderBytes(string folder)
    {
        long total = 0;
        if (!Directory.Exists(folder)) return 0;
        foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            try { total += new FileInfo(file).Length; }
            catch (IOException) { /* gone between listing and reading */ }
        }
        return total;
    }

    public static string Sha256Of(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    public void Dispose()
    {
        Store.Dispose();
        _paths.Dispose();
    }
}

/// <summary>
/// Slow lane (D9): model delivery against Meta's real checkpoint. The macOS 15 package is built from the real download
/// into a temp data root, its tree hash must equal the manifest's pin, and the model must separate the generated golden
/// clips within the engine's quality bar (every stem at least 40 dB against the Python reference). The macOS 14 package
/// is built from the same checkpoint and must match its own pin, and so is the Windows ONNX package (W2). Needs the network once for the 84 MB checkpoint
/// (<c>dl.fbaipublicfiles.com</c>), the gitignored templates and the generated golden clips.
/// </summary>
[Slow]
[Collection("coreml-gpu")]
public class ModelDeliverySlowTests(ModelDeliveryFixture fixture, ITestOutputHelper output) : IClassFixture<ModelDeliveryFixture>
{
    private const double MinSnrDb = 40; // the bar NativeModelSlowTests holds the same engine to

    private void Say(string line)
    {
        Console.WriteLine(line);
        output.WriteLine(line);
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

    /// <summary>Separates every generated clip through the delivered model; returns the worst per-stem SNR and a line per clip.</summary>
    private static async Task<(double Worst, List<string> Lines, List<string> Failures)> SeparateGoldenClipsAsync(ModelDelivery delivery)
    {
        using var model = await delivery.Registry.CreateAsync(DefaultManifest.DefaultModelId);
        Assert.Equal("coreml", model.Descriptor.EngineKind);
        var separator = new GridSeparator(model);
        double worst = double.PositiveInfinity;
        var lines = new List<string>();
        var failures = new List<string>();
        foreach (var clip in Clips())
        {
            var track = separator.Prepare(clip.Mix);
            var plan = new ChunkPlan(clip.Mix.Length, clip.ChunkSamples);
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

            var parts = new List<string>();
            for (int s = 0; s < separator.Sources.Count; s++)
            {
                double signal = 0, noise = 0;
                for (long i = 2 * s * n; i < 2 * (s + 1) * n; i++)
                {
                    double want = clip.Stems[i], diff = want - all[i];
                    signal += want * want;
                    noise += diff * diff;
                }
                double snr = noise == 0 ? double.PositiveInfinity : 10 * Math.Log10(signal / noise);
                worst = Math.Min(worst, snr);
                parts.Add($"{separator.Sources[s]} {snr:0.0}");
                if (!(snr >= MinSnrDb)) failures.Add($"{clip.Name} {separator.Sources[s]}: {snr:0.0} dB");
            }
            lines.Add($"{clip.Name}: {string.Join(", ", parts)} dB");
        }
        return (worst, lines, failures);
    }

    [Fact]
    public async Task Meta_checkpoint_builds_the_macOS_15_model_with_the_pinned_tree_hash()
    {
        var delivery = fixture.Sequoia;
        var (entry, file, build) = await delivery.EntryAsync();
        Assert.Equal(DefaultManifest.HtdemucsPackages[0].Name, file.Name);
        Assert.Equal(DefaultManifest.HtdemucsPackages[0].TreeSha256, build.TreeSha256);

        // The real file from Meta's server is what the manifest pins, byte for byte.
        string checkpoint = delivery.Store.CheckpointPath(build);
        Assert.Equal(build.Checkpoint.Size, new FileInfo(checkpoint).Length);
        Assert.Equal(build.Checkpoint.Sha256, ModelDelivery.Sha256Of(checkpoint));
        Assert.Equal("https://dl.fbaipublicfiles.com/demucs/hybrid_transformer/955717e8-8726e21a.th", build.Checkpoint.Url);

        // The built model is the pinned one, on disk and as the store recorded it.
        string package = Path.Combine(delivery.ModelDir, file.Name);
        string tree = await TreeHash.ComputeAsync(package);
        Say($"DELIVERY macOS 15 tree {tree}; installed in {delivery.InstallSeconds:0.0} s (download, check, fill); " +
            $"peak data root {delivery.PeakDiskBytes / 1e6:0} MB; test host working set grew by at most {delivery.PeakWorkingSetGrowthBytes / 1e6:0} MB");
        Assert.Equal("833d36cc375522a0bd6e7f4fe5b529191bde91f8866be6995a863b7cac107422", tree);
        Assert.Equal(build.TreeSha256, tree);
        Assert.Equal(tree, (await File.ReadAllTextAsync(Path.Combine(delivery.ModelDir, file.TreeHashFileName))).Trim());
        Assert.True((await delivery.Store.VerifyAsync(entry.Id)).Ok);
        Assert.True(Assert.Single(await delivery.Store.ListAsync()).Installed);
        Assert.Empty(Directory.GetDirectories(delivery.ModelDir, ".build-*"));
        Assert.False(File.Exists(checkpoint + ModelStore.PartialSuffix));

        // Only this Mac's package, and the yes is on record.
        Assert.False(Directory.Exists(Path.Combine(delivery.ModelDir, DefaultManifest.HtdemucsPackages[1].Name)));
        Assert.NotNull(await delivery.Consent.GetAsync());

        // Disk and memory stay modest: checkpoint (84 MB) plus the model (210 MB) plus a little; the fill streams.
        Assert.True(delivery.PeakDiskBytes < 450_000_000, $"peak data root {delivery.PeakDiskBytes / 1e6:0} MB");
        Assert.True(delivery.PeakWorkingSetGrowthBytes < 400_000_000, $"working set grew by {delivery.PeakWorkingSetGrowthBytes / 1e6:0} MB during the install");
    }

    [Fact]
    public async Task The_delivered_macOS_15_model_separates_every_golden_clip_within_the_quality_bar()
    {
        var (worst, lines, failures) = await SeparateGoldenClipsAsync(fixture.Sequoia);
        foreach (string line in lines) Say($"DELIVERED macOS 15 {line}");
        Say($"DELIVERED macOS 15 worst stem {worst:0.0} dB (bar {MinSnrDb} dB)");
        Assert.True(failures.Count == 0, "below 40 dB: " + string.Join("; ", failures));
    }

    [Fact]
    public async Task The_macOS_14_entry_builds_from_the_same_checkpoint_and_matches_its_pinned_tree_hash()
    {
        var sonoma = await fixture.GetSonomaAsync();
        var (entry, file, build) = await sonoma.EntryAsync();
        Assert.Equal(DefaultManifest.HtdemucsPackages[1].Name, file.Name);

        string package = Path.Combine(sonoma.ModelDir, file.Name);
        string tree = await TreeHash.ComputeAsync(package);
        Say($"DELIVERY macOS 14 tree {tree}; installed in {sonoma.InstallSeconds:0.0} s");
        Assert.Equal("8d9ec45ffd7926ae452dadba36b261d9b19b11f1655671508029dff1a6257123", tree);
        Assert.Equal(build.TreeSha256, tree);
        Assert.Equal(tree, (await File.ReadAllTextAsync(Path.Combine(sonoma.ModelDir, file.TreeHashFileName))).Trim());
        Assert.True((await sonoma.Store.VerifyAsync(entry.Id)).Ok);
        Assert.False(Directory.Exists(Path.Combine(sonoma.ModelDir, DefaultManifest.HtdemucsPackages[0].Name)));

        // It is a different package from the macOS 15 one (the iOS 17 opset), so the hashes must differ.
        Assert.NotEqual(DefaultManifest.HtdemucsPackages[0].TreeSha256, tree);

        // And it works: this Mac runs the Sonoma package, and the same bar holds.
        var (worst, lines, failures) = await SeparateGoldenClipsAsync(sonoma);
        foreach (string line in lines) Say($"DELIVERED macOS 14 {line}");
        Say($"DELIVERED macOS 14 worst stem {worst:0.0} dB (bar {MinSnrDb} dB)");
        Assert.True(failures.Count == 0, "below 40 dB: " + string.Join("; ", failures));
    }

    [Fact]
    public async Task The_windows_entry_builds_the_onnx_package_from_the_same_checkpoint_with_its_pinned_tree_hash()
    {
        // W2: the store as a Windows machine runs it (the fill is OS-neutral), from the checkpoint this run downloaded.
        var windows = await fixture.GetWindowsAsync();
        var (entry, file, build) = await windows.EntryAsync();
        Assert.Equal((DefaultManifest.OnnxEngine, PlatformKind.Windows), (entry.Engine, entry.OS!.Value));
        Assert.Equal(DefaultManifest.HtdemucsOnnxPackage.Name, file.Name);

        string package = Path.Combine(windows.ModelDir, file.Name);
        string tree = await TreeHash.ComputeAsync(package);
        Say($"DELIVERY windows (onnx) tree {tree}; installed in {windows.InstallSeconds:0.0} s; peak data root {windows.PeakDiskBytes / 1e6:0} MB; " +
            $"working set grew by at most {windows.PeakWorkingSetGrowthBytes / 1e6:0} MB");
        Assert.Equal("55662470173e4650fbba8a183fc43bd54642cd2b998880d387386c8c3612be15", tree);
        Assert.Equal(build.TreeSha256, tree);
        Assert.Equal(tree, (await File.ReadAllTextAsync(Path.Combine(windows.ModelDir, file.TreeHashFileName))).Trim());
        Assert.True((await windows.Store.VerifyAsync(entry.Id)).Ok);

        // The folder the ONNX engine loads: the graph and its one external weights file, byte-identical to the export
        // (scripts/make_template.py --target onnx --real --compare checked the same bytes against a real export).
        Assert.Equal(new[] { DefaultManifest.OnnxGraphFile, DefaultManifest.OnnxWeightsFile },
            Directory.GetFiles(package).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal("ed1fdbfbdffa61257ccaef95e397f4dc31a24186b0ec6051de5a94f40683337a",
            ModelDelivery.Sha256Of(Path.Combine(package, DefaultManifest.OnnxWeightsFile)));
        Assert.Equal(167_937_824, new FileInfo(Path.Combine(package, DefaultManifest.OnnxWeightsFile)).Length);
        foreach (var mac in DefaultManifest.HtdemucsPackages)
            Assert.False(Directory.Exists(Path.Combine(windows.ModelDir, mac.Name)));
        Assert.True(windows.PeakWorkingSetGrowthBytes < 400_000_000, $"working set grew by {windows.PeakWorkingSetGrowthBytes / 1e6:0} MB during the install");
    }
}

/// <summary>
/// The macOS 15 delivery, done once from Meta's real server. The macOS 14 delivery is built on demand from the kept
/// checkpoint (placed in that root's <c>model-archives/</c>, which the store accepts only at the pinned size and whose
/// result must match the tree hash), so a run downloads Meta's file once, not twice.
/// </summary>
public sealed class ModelDeliveryFixture : IAsyncLifetime
{
    private ModelDelivery? _sequoia;
    private ModelDelivery? _sonoma;
    private ModelDelivery? _windows;

    internal ModelDelivery Sequoia => _sequoia ?? throw new InvalidOperationException("not initialized");

    public async ValueTask InitializeAsync()
    {
        _sequoia = new ModelDelivery(new Version(15, 7, 4));
        await _sequoia.InstallAsync();
    }

    internal async Task<ModelDelivery> GetSonomaAsync()
    {
        if (_sonoma is not null) return _sonoma;
        var delivery = new ModelDelivery(new Version(14, 2));
        var (_, _, build) = await delivery.EntryAsync();
        string kept = Sequoia.Store.CheckpointPath(build);
        string target = delivery.Store.CheckpointPath(build);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(kept, target);
        await delivery.InstallAsync();
        return _sonoma = delivery;
    }

    /// <summary>The Windows (ONNX) delivery, from the kept checkpoint like the macOS 14 one.</summary>
    internal async Task<ModelDelivery> GetWindowsAsync()
    {
        if (_windows is not null) return _windows;
        var delivery = new ModelDelivery(null, platform: PlatformKind.Windows);
        var (_, _, build) = await delivery.EntryAsync();
        string kept = Sequoia.Store.CheckpointPath(build);
        string target = delivery.Store.CheckpointPath(build);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(kept, target);
        await delivery.InstallAsync();
        return _windows = delivery;
    }

    public ValueTask DisposeAsync()
    {
        _windows?.Dispose();
        _sonoma?.Dispose();
        _sequoia?.Dispose();
        return ValueTask.CompletedTask;
    }
}
