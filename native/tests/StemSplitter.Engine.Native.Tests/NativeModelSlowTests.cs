#pragma warning disable xUnit1051 // long GPU tests: responsiveness to a cancelled run is not worth a token on every call
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Models;
using StemSplitter.Core.Tests;
using StemSplitter.Tests;

namespace StemSplitter.Engine.Native.Tests;

/// <summary>
/// Slow lane: the native engine on this Mac's GPU against the engine spike's gate (<c>docs/native-engine-spike.md</c>).
/// Quality against the Python reference in <c>native/golden/generated/</c> (<c>scripts/make_golden.py --model</c>),
/// chunked against whole-file, repeatability with and without other GPU work, and speed through the product's
/// <see cref="BenchmarkRunner"/>. No Python process runs in any of these.
/// </summary>
[Slow]
[Collection("coreml-gpu")]
public class NativeModelSlowTests(NativeModelFixture fixture, ITestOutputHelper output) : IClassFixture<NativeModelFixture>
{
    private const double MinSnrDb = 40;
    private const float ChunkedTolerance = 1e-5f;

    // The spike's whole-file realtime factor on 1.m4a (51.27x, 51.71x, 51.53x) and the share product code must keep.
    private const double SpikeRealtimeFactor = 51.5;
    private const double MinShareOfSpike = 0.8;

    private void Say(string line)
    {
        Console.WriteLine(line);
        output.WriteLine(line);
    }

    private sealed record Clip(string Name, AudioBuffer Mix, float[] Stems, int ChunkSamples, IReadOnlyList<string> Sources);

    private static IReadOnlyList<Clip> GeneratedClips()
    {
        string dir = GoldenFiles.Dir("generated");
        var files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.json").Order(StringComparer.Ordinal).ToArray() : Array.Empty<string>();
        if (files.Length == 0) Assert.Fail($"No generated clips in {dir}. Run: .venv/bin/python scripts/make_golden.py --model");
        var clips = new List<Clip>();
        foreach (string file in files)
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
            var c = doc.RootElement;
            int n = c.GetProperty("num_samples").GetInt32();
            clips.Add(new Clip(
                c.GetProperty("name").GetString()!,
                new AudioBuffer(GoldenFiles.Floats("generated", c.GetProperty("mix").GetString()!), 2, n),
                GoldenFiles.Floats("generated", c.GetProperty("stems").GetString()!),
                c.GetProperty("chunk_samples").GetInt32(),
                c.GetProperty("sources").EnumerateArray().Select(e => e.GetString()!).ToList()));
        }
        return clips;
    }

    private static float[] Separate(ISeparator separator, PreparedTrack track, ChunkPlan plan)
    {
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

    [Fact]
    public async Task Loading_compiles_once_with_progress_warms_up_and_loads_fast_from_the_cache()
    {
        var stages = fixture.FirstLoadProgress.Stages;
        Say($"FIRST LOAD install {fixture.InstallSeconds:0.00}s (unzip and tree hash), compile {fixture.Model.CompileSeconds:0.00}s, " +
            $"load {fixture.Model.LoadSeconds:0.00}s, warm-up {fixture.Model.WarmUpSeconds:0.00}s, total {fixture.FirstLoadSeconds:0.00}s; stages {string.Join(", ", stages)}");
        Assert.Equal(new[] { EngineLoadStage.Compiling, EngineLoadStage.Loading, EngineLoadStage.WarmingUp, EngineLoadStage.Ready }, stages);
        Assert.True(fixture.Model.CompileSeconds > 0);
        Assert.Equal("coreml", fixture.Model.Descriptor.EngineKind);

        // Cached: no compile, and load plus the first real 10 s chunk well inside the gate's 10 s.
        var progress = new ProgressLog();
        var watch = Stopwatch.StartNew();
        using var again = await fixture.LoadAgainAsync(progress);
        var separator = new GridSeparator(again);
        var clip = GeneratedClips()[0];
        var track = separator.Prepare(clip.Mix);
        var plan = new ChunkPlan(clip.Mix.Length, 441000);
        separator.SeparateChunk(track, plan, 0, new float[separator.Sources.Count * 2 * (int)(plan.Bounds(0).End - plan.Bounds(0).Start)]);
        double loadPlusFirst = watch.Elapsed.TotalSeconds;
        Say($"CACHED LOAD load {again.LoadSeconds:0.00}s, warm-up {again.WarmUpSeconds:0.00}s, load plus first 10 s chunk {loadPlusFirst:0.00}s");

        Assert.Equal(0, again.CompileSeconds);
        Assert.DoesNotContain(EngineLoadStage.Compiling, progress.Stages);
        Assert.True(loadPlusFirst <= 10, $"load plus first chunk took {loadPlusFirst:0.00}s (gate 10 s)");
    }

    [Fact]
    public void Quality_gate_every_stem_is_at_least_40_dB_against_python_on_every_generated_clip()
    {
        var separator = new GridSeparator(fixture.Model);
        fixture.Model.ResetTimings();
        double worst = double.PositiveInfinity;
        var failures = new List<string>();
        foreach (var clip in GeneratedClips())
        {
            Assert.Equal(clip.Sources, separator.Sources);
            var track = separator.Prepare(clip.Mix);
            var stems = Separate(separator, track, new ChunkPlan(clip.Mix.Length, clip.ChunkSamples));
            long n = clip.Mix.Length;
            var line = new List<string>();
            for (int s = 0; s < separator.Sources.Count; s++)
            {
                double signal = 0, noise = 0;
                for (long i = 2 * s * n; i < 2 * (s + 1) * n; i++)
                {
                    double want = clip.Stems[i], diff = want - stems[i];
                    signal += want * want;
                    noise += diff * diff;
                }
                double snr = noise == 0 ? double.PositiveInfinity : 10 * Math.Log10(signal / noise);
                worst = Math.Min(worst, snr);
                line.Add($"{separator.Sources[s]} {snr:0.0}");
                if (!(snr >= MinSnrDb)) failures.Add($"{clip.Name} {separator.Sources[s]}: {snr:0.0} dB");
            }
            Say($"QUALITY {clip.Name}: {string.Join(", ", line)} dB");
        }
        var t = fixture.Model.Timings;
        Say($"QUALITY worst stem {worst:0.0} dB. Window time over {t.Windows} windows: spec {1000 * t.SpecSeconds / t.Windows:0.0} ms, " +
            $"network {1000 * t.NetworkSeconds / t.Windows:0.0} ms, ispec and add {1000 * t.ISpecSeconds / t.Windows:0.0} ms; spectral share {100 * t.SpectralShare:0.0}%");
        Assert.True(failures.Count == 0, "below 40 dB: " + string.Join("; ", failures));
    }

    [Fact]
    public void Native_chunked_equals_native_whole_file()
    {
        var separator = new GridSeparator(fixture.Model);
        foreach (var clip in GeneratedClips().Take(2))
        {
            var track = separator.Prepare(clip.Mix);
            long n = clip.Mix.Length;
            var chunked = Separate(separator, track, new ChunkPlan(n, clip.ChunkSamples));
            var whole = Separate(separator, track, new ChunkPlan(n, (int)n));
            float max = 0;
            for (int i = 0; i < whole.Length; i++) max = Math.Max(max, Math.Abs(whole[i] - chunked[i]));
            Say($"CHUNKED {clip.Name}: max abs difference to whole-file {max:E2} ({n} samples, {new ChunkPlan(n, clip.ChunkSamples).NumChunks} chunks)");
            Assert.True(max <= ChunkedTolerance, $"{clip.Name}: chunked differs from whole-file by {max}");
        }
    }

    [Fact]
    public async Task The_same_window_gives_bit_identical_output_alone_and_while_other_gpu_work_runs()
    {
        var model = fixture.Model;
        int seg = model.Descriptor.SegmentSamples;
        int outLength = model.Descriptor.Sources.Count * 2 * seg;
        var clip = GeneratedClips().First(c => c.Name.StartsWith("track", StringComparison.Ordinal));
        var separator = new GridSeparator(model);
        var normalized = separator.Prepare(clip.Mix).Mix;
        var mix = new float[2 * seg];
        for (int c = 0; c < 2; c++) normalized.Channel(c)[..seg].CopyTo(mix.AsSpan(c * seg, seg));

        var reference = new float[outLength];
        model.Infer(mix, reference);
        var output = new float[outLength];
        int alone = 30, contended = 30, differ = 0;
        for (int i = 0; i < alone; i++)
        {
            model.Infer(mix, output);
            if (!output.AsSpan().SequenceEqual(reference)) differ++;
        }

        // Other GPU work: a second Core ML instance of the same model runs other windows flat out on another thread.
        using var other = await fixture.LoadAgainAsync();
        using var stop = new CancellationTokenSource();
        int otherWindows = 0;
        var load = Task.Run(() =>
        {
            var otherMix = new float[2 * seg];
            var otherOut = new float[outLength];
            for (int k = 0; !stop.IsCancellationRequested; k++)
            {
                for (int i = 0; i < otherMix.Length; i++) otherMix[i] = 0.5f * MathF.Sin(i * (0.003f + 0.001f * (k % 7)));
                other.Infer(otherMix, otherOut);
                Interlocked.Increment(ref otherWindows);
            }
        });
        while (Volatile.Read(ref otherWindows) == 0 && !load.IsCompleted) await Task.Delay(10);
        int differUnderLoad = 0;
        for (int i = 0; i < contended; i++)
        {
            model.Infer(mix, output);
            if (!output.AsSpan().SequenceEqual(reference)) differUnderLoad++;
        }
        stop.Cancel();
        await load;

        Say($"REPEAT {differ} of {alone} windows differ alone; {differUnderLoad} of {contended} differ while a second Core ML instance ran {otherWindows} windows");
        Assert.Equal(0, differ);
        Assert.Equal(0, differUnderLoad);
        Assert.True(otherWindows >= contended / 2, "the competing GPU work barely ran");
    }

    [Fact]
    public async Task The_speed_gate_holds_through_the_benchmark_runner()
    {
        var runner = fixture.Host.Get<BenchmarkRunner>();

        // Whole file, as the spike measured it: one grid pass over all of test-tracks/1.m4a (339 s), or a synthetic
        // clip of the same length (compute does not depend on content) when the decoded track is not on disk.
        string whole1 = Path.Combine(NativeTestModel.NativeDir, "spikes", "engine", "ref", "whole1.mix.f32");
        AudioBuffer? clip = null;
        string source = "synthetic 339 s";
        if (File.Exists(whole1))
        {
            var data = GoldenFiles.Floats(Path.GetFullPath(Path.GetDirectoryName(whole1)!), Path.GetFileName(whole1));
            clip = new AudioBuffer(data, 2, data.Length / 2);
            source = "1.m4a (339 s)";
        }
        double seconds = clip is null ? 339.0 : clip.Length / 44100.0;
        var wholeFile = await runner.RunAsync(DefaultManifest.DefaultModelId,
            new BenchmarkOptions { ChunkSeconds = seconds, SyntheticClipSeconds = seconds, WarmRuns = 1 }, clip, source);

        // The player's view: 10 s chunks, cold then warm.
        var chunks = await runner.RunAsync(DefaultManifest.DefaultModelId, new BenchmarkOptions { SyntheticClipSeconds = 60, WarmRuns = 3 });

        Say($"SPEED whole file {source}: {wholeFile.RealtimeFactor:0.0}x realtime ({wholeFile.ClipProcessSeconds:0.00}s, {wholeFile.WindowCount} windows, " +
            $"window p50 {wholeFile.WindowP50Seconds:0.000}s p99 {wholeFile.WindowP99Seconds:0.000}s); load {wholeFile.LoadSeconds:0.00}s");
        Say($"SPEED 10 s chunks: cold {chunks.ColdChunkSeconds:0.000}s, warm {chunks.WarmChunkSeconds:0.000}s " +
            $"({string.Join(", ", chunks.WarmChunkRuns.Select(r => r.ToString("0.000")))}), {chunks.RealtimeFactor:0.0}x over 60 s in 10 s chunks, " +
            $"load {chunks.LoadSeconds:0.00}s, peak memory {chunks.PeakMemoryBytes / 1e9:0.0} GB, tier {chunks.Tier}");
        output.WriteLine(wholeFile.ToJson());
        output.WriteLine(chunks.ToJson());

        Assert.Equal("coreml", wholeFile.Engine);
        Assert.Equal("coreml", chunks.Engine);
        double floor = MinShareOfSpike * SpikeRealtimeFactor;
        Assert.True(wholeFile.RealtimeFactor >= floor, $"whole file {wholeFile.RealtimeFactor:0.0}x is below {floor:0.0}x (80% of the spike's {SpikeRealtimeFactor}x)");
        Assert.True(wholeFile.RealtimeFactor >= 15, "the gate's 15x");
        Assert.True(chunks.WarmChunkSeconds <= 1.0, $"warm 10 s chunk {chunks.WarmChunkSeconds:0.000}s (gate 1.0 s)");
        Assert.True(chunks.LoadSeconds + chunks.ColdChunkSeconds <= 10, "load plus first chunk (gate 10 s)");
        Assert.Equal(HardwareTier.Gpu, chunks.Tier);
    }

    [Fact]
    public async Task Both_spectral_backends_give_the_same_stems_and_their_share_of_window_time_is_measured()
    {
        var store = fixture.Host.Get<ModelStore>();
        var entry = (await store.LoadManifestAsync()).Manifest.Find(DefaultManifest.DefaultModelId)!;
        string dir = store.ModelDirectory(entry.Id);
        using var managed = Assert.IsType<NativeWindowModel>(
            new NativeWindowModelFactory(new NativeWindowModelOptions { Spectral = SpectralBackend.Managed }).Create(entry, dir));
        var accelerate = fixture.Model;
        Assert.Equal(SpectralBackend.Accelerate, accelerate.Spectral);

        var clip = GeneratedClips().First(c => c.Name.StartsWith("track", StringComparison.Ordinal));
        var share = new List<string>();
        float[]? first = null;
        float worst = 0;
        foreach (var model in new[] { accelerate, managed })
        {
            var separator = new GridSeparator(model);
            var track = separator.Prepare(clip.Mix);
            model.ResetTimings();
            var stems = Separate(separator, track, new ChunkPlan(clip.Mix.Length, clip.ChunkSamples));
            var t = model.Timings;
            share.Add($"{model.Spectral}: spec {1000 * t.SpecSeconds / t.Windows:0.0} ms, network {1000 * t.NetworkSeconds / t.Windows:0.0} ms, " +
                      $"ispec and add {1000 * t.ISpecSeconds / t.Windows:0.0} ms, spectral share {100 * t.SpectralShare:0.0}% over {t.Windows} windows");
            if (first is null) { first = stems; continue; }
            for (int i = 0; i < stems.Length; i++) worst = Math.Max(worst, Math.Abs(stems[i] - first[i]));
        }
#if DEBUG
        const string build = "Debug";
#else
        const string build = "Release";
#endif
        foreach (string line in share) Say($"SPECTRAL ({build} build) {line}");
        Say($"SPECTRAL {clip.Name}: max abs difference between the backends {worst:E2}");
        Assert.True(worst <= 1e-5f, $"the two spectral backends differ by {worst}");
        Assert.True(accelerate.Timings.SpectralShare <= 0.15, $"the Accelerate spectral share is {accelerate.Timings.SpectralShare:P1}, over 15%");
    }

    [Fact]
    public async Task The_production_host_runs_the_native_model_when_it_is_installed()
    {
        var model = fixture.Host.Get<IWindowModel>();
        var separator = fixture.Host.Get<ISeparator>();

        Assert.IsType<NativeWindowModel>(model);
        Assert.Same(model, fixture.Host.Get<IWindowModel>());
        Assert.Equal("coreml", model.Descriptor.EngineKind);
        Assert.Equal("htdemucs", separator.Name);
        Assert.Equal(EngineLoadStage.Ready, fixture.Host.Get<EngineLoadMonitor>().Latest?.Stage);

        // STEM_ENGINE=python picks the sidecar instead (checked through the choice; nothing is started here).
        var forced = new WindowModelRegistry(fixture.Host.Get<ModelStore>(), fixture.Host.Services.GetServices<IWindowModelFactory>(),
            new WindowModelRegistryOptions(ForcedEngine: "python", FallbackEngine: "python"));
        var choice = await forced.ChooseAsync(DefaultManifest.DefaultModelId);
        Assert.Equal("python", choice.Entry?.Engine);
    }
}

/// <summary>GPU-heavy classes run one at a time.</summary>
[CollectionDefinition("coreml-gpu", DisableParallelization = true)]
public sealed class CoreMLGpuCollection;
