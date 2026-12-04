#pragma warning disable xUnit1051 // long model tests: responsiveness to a cancelled run is not worth a token on every call
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Models;
using StemSplitter.Core.Tests;
using StemSplitter.Tests;

namespace StemSplitter.Engine.Onnx.Tests;

/// <summary>
/// Slow lane: the ONNX engine through the product code against the engine spike's M1 gate (<c>docs/native-engine-spike.md</c>,
/// <c>docs/onnx-engine-spike.md</c>). On Windows with a graphics card this is DirectML (the Windows lane runs it on BEAST);
/// elsewhere, and on DevBox1, the CPU provider. Quality against the Python reference in <c>native/golden/generated/</c>,
/// chunked against whole-file, repeatability alone and with a second session running, the load self-check (including
/// that it catches DirectML's fusion bug), and speed through the product's <see cref="BenchmarkRunner"/>. The speed gate
/// is asserted on DirectML only; the CPU provider's speed is recorded (D12: 3x to 6x, below the gate by design).
/// </summary>
[Slow]
[Collection("onnx-model")]
public class OnnxModelSlowTests(OnnxModelFixture fixture, ITestOutputHelper output) : IClassFixture<OnnxModelFixture>
{
    private const double MinSnrDb = 40;
    private const float ChunkedTolerance = 1e-5f;

    private bool OnGpu => fixture.Model.Provider == OnnxProvider.DirectML;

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
    public void Loading_runs_on_the_expected_provider_and_the_check_reference_is_computed_once()
    {
        var m = fixture.Model;
        Say($"MACHINE {Environment.MachineName}, {Environment.ProcessorCount} logical cores, {System.Runtime.InteropServices.RuntimeInformation.OSDescription}; " +
            $"ONNX Runtime {OnnxRuntimeInfo.Probe().Version}, DirectML in the runtime: {OnnxRuntimeInfo.Probe().HasDirectML}; model {fixture.GraphPath}");
        Say($"FIRST LOAD install {fixture.InstallSeconds:0.00}s, load {fixture.FirstLoadSeconds:0.00}s (CPU reference {fixture.FirstReferenceSeconds:0.00}s); " +
            $"stages {string.Join(", ", fixture.FirstLoadProgress.Stages)}");
        Say($"CACHED LOAD {fixture.CachedLoadSeconds:0.00}s (session {m.LoadSeconds:0.00}s, check {m.SelfCheckSeconds:0.00}s); provider {m.ComputeUnits}; " +
            $"check against the CPU {(m.SelfCheckStemSnrDb.Count == 0 ? "n/a" : string.Join(", ", m.SelfCheckStemSnrDb.Select(v => v.ToString("0.0"))) + " dB")}; note {m.FallbackReason ?? "none"}; stages {string.Join(", ", fixture.CachedLoadProgress.Stages)}");

        Assert.Equal("onnx", m.Descriptor.EngineKind);
        if (OnnxTestModel.Expect is { } expect)
        {
            Assert.Equal(expect, m.ComputeUnits);
            if (expect == "directml") Assert.Null(m.FallbackReason);
        }
        Assert.Equal(EngineLoadStage.Ready, fixture.CachedLoadProgress.Stages[^1]);
        Assert.Equal(new EngineCompute(m.ComputeUnits, m.FallbackReason), fixture.CachedLoadProgress.Items[^1].Compute);
        Assert.DoesNotContain(EngineLoadStage.Compiling, fixture.CachedLoadProgress.Stages);
        if (OnGpu)
        {
            Assert.Contains(EngineLoadStage.Compiling, fixture.FirstLoadProgress.Stages);
            Assert.True(m.SelfCheckSnrDb >= new OnnxWindowModelOptions().SelfCheckMinSnrDb, $"check {m.SelfCheckSnrDb} dB");
        }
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
            Say($"QUALITY ({fixture.Model.ComputeUnits}) {clip.Name}: {string.Join(", ", line)} dB");
        }
        var t = fixture.Model.Timings;
        Say($"QUALITY ({fixture.Model.ComputeUnits}) worst stem {worst:0.0} dB. Window time over {t.Windows} windows: spec {1000 * t.SpecSeconds / t.Windows:0.0} ms, " +
            $"network {1000 * t.NetworkSeconds / t.Windows:0.0} ms, ispec and add {1000 * t.ISpecSeconds / t.Windows:0.0} ms; spectral share {100 * t.SpectralShare:0.0}%");
        Assert.True(failures.Count == 0, "below 40 dB: " + string.Join("; ", failures));
    }

    [Fact]
    public void Chunked_equals_whole_file()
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
            Say($"CHUNKED ({fixture.Model.ComputeUnits}) {clip.Name}: max abs difference to whole-file {max:E2} ({n} samples, {new ChunkPlan(n, clip.ChunkSamples).NumChunks} chunks)");
            Assert.True(max <= ChunkedTolerance, $"{clip.Name}: chunked differs from whole-file by {max}");
        }
    }

    [Fact]
    public async Task The_same_window_gives_bit_identical_output_alone_and_while_a_second_session_runs()
    {
        var model = fixture.Model;
        int seg = model.Descriptor.SegmentSamples;
        int outLength = model.Descriptor.Sources.Count * 2 * seg;
        var clip = GeneratedClips().First(c => c.Name.StartsWith("track", StringComparison.Ordinal));
        var separator = new GridSeparator(model);
        var normalized = separator.Prepare(clip.Mix).Mix;
        var mix = new float[2 * seg];
        for (int c = 0; c < 2; c++) normalized.Channel(c)[..seg].CopyTo(mix.AsSpan(c * seg, seg));

        // DirectML is where repeatability can break (D12: 0 of 300 under contention on BEAST); the CPU is cheaper to
        // check less often. A second CPU session needs about 2 GB more, so a small machine checks alone only.
        int alone = OnGpu ? 30 : 10, contended = OnGpu ? 30 : 10;
        bool contend = OnGpu || GC.GetGCMemoryInfo().TotalAvailableMemoryBytes >= 16L << 30;

        var reference = new float[outLength];
        model.Infer(mix, reference);
        var again = new float[outLength];
        int differ = 0;
        for (int i = 0; i < alone; i++)
        {
            model.Infer(mix, again);
            if (!again.AsSpan().SequenceEqual(reference)) differ++;
        }

        int differUnderLoad = 0, otherWindows = 0;
        if (contend)
        {
            using var other = await fixture.LoadAgainAsync();
            using var stop = new CancellationTokenSource();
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
            for (int i = 0; i < contended; i++)
            {
                model.Infer(mix, again);
                if (!again.AsSpan().SequenceEqual(reference)) differUnderLoad++;
            }
            stop.Cancel();
            await load;
        }

        Say($"REPEAT ({model.ComputeUnits}) {differ} of {alone} windows differ alone; " +
            (contend ? $"{differUnderLoad} of {contended} differ while a second session ran {otherWindows} windows" : "no contended run (under 16 GB of memory)"));
        Assert.Equal(0, differ);
        Assert.Equal(0, differUnderLoad);
        if (contend) Assert.True(otherWindows >= 1, "the competing session never ran");
    }

    [Fact]
    public async Task The_speed_gate_holds_on_DirectML_through_the_benchmark_runner()
    {
        var runner = fixture.Host.Get<BenchmarkRunner>();

        // Whole file, as the spikes measured it: test-tracks/1.m4a (339 s) decoded, or a synthetic clip of the same length.
        string whole1 = Path.Combine(OnnxTestModel.NativeDir, "spikes", "engine", "ref", "whole1.mix.f32");
        AudioBuffer? clip = null;
        string source = "synthetic 339 s";
        if (File.Exists(whole1))
        {
            var data = GoldenFiles.Floats(Path.GetFullPath(Path.GetDirectoryName(whole1)!), Path.GetFileName(whole1));
            clip = new AudioBuffer(data, 2, data.Length / 2);
            source = "1.m4a (339 s)";
        }
        double seconds = clip is null ? 339.0 : clip.Length / 44100.0;

        // The model already loaded (a second instance would double the memory on an 8 GB machine); its load time is the
        // cached load every start after the first makes.
        var model = fixture.Model;
        var wholeFile = await runner.RunAsync(model, fixture.CachedLoadSeconds,
            new BenchmarkOptions { ChunkSeconds = seconds, SyntheticClipSeconds = seconds, WarmRuns = 1 }, clip, source);
        clip = null;
        var chunks = await runner.RunAsync(model, fixture.CachedLoadSeconds, new BenchmarkOptions { SyntheticClipSeconds = 60, WarmRuns = 3 });

        // The gate's "load plus first chunk": a fresh load, then its first 10 s chunk. A machine with under 16 GB adds
        // the fixture's cached load and the benchmark's cold chunk instead of holding a second model.
        double loadPlusFirst;
        if (OnGpu || GC.GetGCMemoryInfo().TotalAvailableMemoryBytes >= 16L << 30)
        {
            var probe = new AudioBuffer(Enumerable.Range(0, 2 * 441000).Select(i => 0.3f * MathF.Sin(i * 0.01f)).ToArray(), 2, 441000);
            var watch = Stopwatch.StartNew();
            using var fresh = await fixture.LoadAgainAsync();
            var separator = new GridSeparator(fresh);
            separator.SeparateChunk(separator.Prepare(probe), new ChunkPlan(probe.Length, 441000), 0, new float[separator.Sources.Count * 2 * 441000]);
            loadPlusFirst = watch.Elapsed.TotalSeconds;
        }
        else loadPlusFirst = fixture.CachedLoadSeconds + chunks.ColdChunkSeconds;

        Say($"SPEED ({wholeFile.ComputeUnits}) whole file {source}: {wholeFile.RealtimeFactor:0.0}x realtime ({wholeFile.ClipProcessSeconds:0.00}s, {wholeFile.WindowCount} windows, " +
            $"window p50 {wholeFile.WindowP50Seconds:0.000}s p99 {wholeFile.WindowP99Seconds:0.000}s)");
        Say($"SPEED ({chunks.ComputeUnits}) 10 s chunks: cold {chunks.ColdChunkSeconds:0.000}s, warm {chunks.WarmChunkSeconds:0.000}s " +
            $"({string.Join(", ", chunks.WarmChunkRuns.Select(r => r.ToString("0.000")))}), {chunks.RealtimeFactor:0.0}x over 60 s in 10 s chunks, " +
            $"cached load {fixture.CachedLoadSeconds:0.00}s, load plus first 10 s chunk {loadPlusFirst:0.00}s, peak memory {chunks.PeakMemoryBytes / 1e9:0.0} GB, tier {chunks.Tier}");
        output.WriteLine(wholeFile.ToJson());
        output.WriteLine(chunks.ToJson());

        Assert.Equal("onnx", wholeFile.Engine);
        Assert.Equal(model.ComputeUnits, chunks.ComputeUnits);
        if (wholeFile.ComputeUnits == "directml")
        {
            Assert.True(wholeFile.RealtimeFactor >= 15, $"whole file {wholeFile.RealtimeFactor:0.0}x (gate 15x)");
            Assert.True(chunks.WarmChunkSeconds <= 1.0, $"warm 10 s chunk {chunks.WarmChunkSeconds:0.000}s (gate 1.0 s)");
            Assert.True(loadPlusFirst <= 10, $"load plus first chunk {loadPlusFirst:0.00}s (gate 10 s)");
            Assert.Equal(HardwareTier.Gpu, chunks.Tier);
        }
    }

    [Fact]
    public async Task The_self_check_catches_DirectMLs_fusion_bug_and_runs_the_cpu_instead()
    {
        if (fixture.Model.Provider != OnnxProvider.DirectML) Assert.Skip("needs DirectML on a graphics card (the Windows lane on BEAST)");

        // The same model with DirectML's graph fusion left on: wrong but repeatable output (D12, -98.7 dB).
        var store = fixture.Host.Get<ModelStore>();
        var entry = (await store.LoadManifestAsync()).Manifest.Find(DefaultManifest.DefaultModelId)!;
        var factory = new OnnxWindowModelFactory(new OnnxWindowModelOptions(), NullLoggerFactory.Instance, OnnxRuntimeInfo.Probe, (path, provider, options) =>
        {
            if (provider == OnnxProvider.Cpu) return OnnxSessions.Open(path, provider, options);
            using var so = new Microsoft.ML.OnnxRuntime.SessionOptions { EnableMemoryPattern = false, ExecutionMode = Microsoft.ML.OnnxRuntime.ExecutionMode.ORT_SEQUENTIAL };
            so.AppendExecutionProvider_DML(options.DirectMLDeviceId);
            return new Microsoft.ML.OnnxRuntime.InferenceSession(path, so);
        }, TimeProvider.System);
        using var model = Assert.IsType<OnnxWindowModel>(factory.Create(entry, store.ModelDirectory(entry.Id)));
        Say($"FUSION BUG provider {model.ComputeUnits}, check {model.SelfCheckSnrDb?.ToString("0.0") ?? "n/a"} dB; {model.FallbackReason}");
        Assert.Equal(OnnxProvider.Cpu, model.Provider);
        Assert.Contains("differ from the CPU's", model.FallbackReason);
    }

    [Fact]
    public async Task Doctor_names_the_provider()
    {
        var result = await fixture.Host.Get<ICommandBus>().ExecuteAsync(CommandNames.Doctor, JsonSerializer.SerializeToElement(new { }), null, CancellationToken.None);
        string summary = result.GetProperty("model").GetProperty("summary").GetString()!;
        Say($"DOCTOR {summary}");
        Assert.Equal("onnx", result.GetProperty("engine").GetString());
        Assert.StartsWith($"The htdemucs model is ready and runs on the onnx engine ({fixture.Model.ComputeUnits}).", summary);
    }
}
