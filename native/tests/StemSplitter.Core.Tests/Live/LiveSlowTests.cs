#pragma warning disable xUnit1051 // slow tests run alone; a cancellation token on every call buys nothing here
using System.Diagnostics;
using System.Text.Json;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Library;
using StemSplitter.Core.Live;
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;
using StemSplitter.Hosting;
using StemSplitter.Tests;

namespace StemSplitter.Core.Tests.Live;

/// <summary>
/// Slow lane: a real file through the live path with the real engine, against the file path, per-stem SNR; the live
/// delay D this machine's calibration gives; and a finalized session read by Python's <c>StemCache</c>. The engine is
/// Core ML when the native test export exists (<c>native/artifacts/test-data</c>, made by the Engine.Native slow tests),
/// else the Python sidecar. Temp library and data roots only.
/// </summary>
[Slow]
[Collection("python-sidecar")]
public class LiveSlowTests(ITestOutputHelper output) : IDisposable
{
    private readonly TempDir _temp = new("stem-live-slow");

    public void Dispose() => _temp.Dispose();

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "stem_splitter", "cache.py"))) return dir.FullName;
        throw new DirectoryNotFoundException("the repo root was not found above " + AppContext.BaseDirectory);
    }

    private void Say(string line)
    {
        Console.WriteLine(line);
        output.WriteLine(line);
    }

    [Fact]
    public async Task A_real_file_through_the_live_path_matches_the_file_path_and_D_is_reported()
    {
        string exportManifest = Path.Combine(Path.GetDirectoryName(GoldenFiles.Root)!, "artifacts", "test-data", "models", "manifest.json");
        bool native = File.Exists(exportManifest);
        if (native)
        {
            Directory.CreateDirectory(_temp.Combine("data", "models"));
            File.Copy(exportManifest, _temp.Combine("data", "models", "manifest.json"));
        }
        await using var host = StemSplitterHost.Create(HostOptions.ForTests(_temp.Path) with { UseFakes = false });
        if (native) await host.Get<ModelStore>().InstallAsync(DefaultManifest.DefaultModelId);
        using var model = await host.Get<WindowModelRegistry>().CreateAsync(DefaultManifest.DefaultModelId);
        Say($"LIVE engine: {model.Descriptor.EngineKind}{(native ? "" : " (the native test export is missing, so the Python sidecar)")}");

        // D as a session on this machine would get it: from the tier calibration of this engine.
        var calibration = await host.Get<TierCalibrator>().EnsureAsync(model);
        var delay = LiveDelay.FromCalibration(calibration, model.Descriptor);
        Assert.True(calibration.WindowP99Seconds > 0, "the calibration should have stored the window p99");
        Assert.Equal("calibration", delay.Basis);
        Say($"LIVE D = {delay.Seconds:0.000} s ({delay.Samples} samples): window {delay.WindowSeconds:0.000} s + 2 x {delay.WindowP99Seconds:0.000} s + {LiveDelay.MarginSeconds:0.0} s " +
            $"(basis {delay.Basis}; calibration {calibration.Tier}, warm 10 s chunk {calibration.WarmChunkSeconds:0.000} s, {calibration.RealtimeFactor:0.0}x)");

        // 60 s of a real track (or a synthetic clip when test-tracks/ is absent).
        string track = Path.Combine(RepoRoot(), "test-tracks", "1.m4a");
        AudioBuffer wav;
        if (File.Exists(track))
        {
            var full = host.Get<IAudioDecoder>().Decode(track);
            long keep = Math.Min(full.Length, 60L * 44100);
            wav = new AudioBuffer(2, keep);
            for (int c = 0; c < 2; c++) full.Channel(c)[..(int)keep].CopyTo(wav.Channel(c));
            Say($"LIVE clip: first {keep / 44100.0:0.0} s of test-tracks/1.m4a");
        }
        else
        {
            wav = IncrementalGridTests.Planar(LiveSessionTests.Music(60));
            Say("LIVE clip: 60 s synthetic (test-tracks/ is absent)");
        }
        long n = wav.Length;
        var interleaved = new float[n * 2];
        for (long i = 0; i < n; i++)
        {
            interleaved[i * 2] = wav.Channel(0)[(int)i];
            interleaved[i * 2 + 1] = wav.Channel(1)[(int)i];
        }

        // The live path: a simulated capture at real pace on a manual clock, no threads.
        var clock = new ManualClock();
        var source = new SyntheticCaptureSource(interleaved, new AudioFormat(44100, 2), clock, new SyntheticCaptureOptions { AtEnd = SyntheticEnd.Stop });
        var live = new float[4 * 2 * n];
        using var session = new LiveSession(source, "1.m4a", model, delay, options: new LiveSessionOptions { RunThreads = false });
        session.Separated += (start, length, stems) =>
        {
            for (int row = 0; row < 8; row++) stems.Slice(row * length, length).CopyTo(live.AsSpan((int)(row * n + start), length));
        };
        var watch = Stopwatch.StartNew();
        session.Start();
        while (!source.ReachedEnd)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            session.PumpCapture();
            session.RunWorker();
        }
        session.Stop();
        double liveSeconds = watch.Elapsed.TotalSeconds;
        Assert.Equal(n, session.FinalSamples);

        // The file path as the app runs it: whole-track normalization, 10 s chunks.
        watch.Restart();
        var separator = new GridSeparator(model);
        var prepared = separator.Prepare(wav);
        var plan = new ChunkPlan(n, 441000);
        var file = new float[4 * 2 * n];
        for (int i = 0; i < plan.NumChunks; i++)
        {
            var (start, end) = plan.Bounds(i);
            int len = (int)(end - start);
            var chunk = new float[8 * len];
            separator.SeparateChunk(prepared, plan, i, chunk);
            for (int row = 0; row < 8; row++) chunk.AsSpan(row * len, len).CopyTo(file.AsSpan((int)(row * n + start), len));
        }
        double fileSeconds = watch.Elapsed.TotalSeconds;

        var times = session.Stats.WindowSeconds.Order().ToArray();
        Say($"LIVE windows: {times.Length}, p50 {BenchmarkRunner.Percentile(times, 0.5):0.000} s, p99 {BenchmarkRunner.Percentile(times, 0.99):0.000} s (the calibration stored {calibration.WindowP99Seconds:0.000} s); " +
            $"live path {liveSeconds:0.0} s, file path {fileSeconds:0.0} s for {n / 44100.0:0.0} s of audio; track mean {prepared.Mean:0.000000}, std {prepared.Std:0.0000}");
        double worst = double.PositiveInfinity;
        for (int s = 0; s < 4; s++)
        {
            double snr = LiveSessionTests.StemSnr(file, live, s, n);
            worst = Math.Min(worst, snr);
            Say($"LIVE SNR {model.Descriptor.Sources[s]}: {snr:0.0} dB (identity normalization against whole-track normalization)");
        }
        Assert.True(worst >= 60, $"a stem is at {worst:0.0} dB; the plan says to switch to a trailing 30 s estimate below 60 dB");
    }

    [Fact]
    public void Python_StemCache_opens_a_finalized_session()
    {
        var audio = LiveSessionTests.Music(2.5, seed: 11);
        long n = audio.Length / 2;
        using var rig = new LiveRig(audio, keep: true);
        rig.Start();
        while (!rig.Source.ReachedEnd) rig.Step();
        rig.Player.ExitLive();
        var info = rig.Session.Stop()!;

        string python = Path.Combine(RepoRoot(), ".venv", "bin", "python");
        Assert.True(File.Exists(python), "the repo's .venv is missing");
        var psi = new ProcessStartInfo(python) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        psi.ArgumentList.Add("-I");
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(Script);
        psi.ArgumentList.Add(RepoRoot());
        psi.ArgumentList.Add(info.Id);
        psi.Environment["STEM_CACHE_DIR"] = rig.Jobs.Root;
        psi.Environment["PATH"] = "/usr/local/bin:/opt/homebrew/bin:/usr/bin:/bin";
        using var process = Process.Start(psi)!;
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, stderr);
        using var doc = JsonDocument.Parse(stdout.Trim().Split('\n')[^1]);
        var root = doc.RootElement;
        output.WriteLine(stdout);

        Assert.Contains(info.Id, root.GetProperty("listed").EnumerateArray().Select(e => e.GetString()));
        var py = root.GetProperty("info");
        Assert.Equal(n, py.GetProperty("num_samples").GetInt64());
        Assert.True(py.GetProperty("complete").GetBoolean());
        Assert.Equal(rig.Model.Descriptor.Sources, py.GetProperty("sources").EnumerateArray().Select(e => e.GetString()));
        Assert.True(root.GetProperty("pinned").GetBoolean());
        Assert.Equal("capture", root.GetProperty("kind").GetString());

        // Python's stems equal the C# library's, sample for sample (both read the same int16).
        using var library = new StemLibrary(rig.Jobs.Root);
        double sum = 0;
        for (int i = 0; i < info.NumChunks; i++) sum += library.ReadChunk(info.Id, i).Sum(v => (double)Math.Abs(v));
        Assert.Equal(sum, root.GetProperty("abs_sum").GetDouble(), 3);

        // Python's decode of source.wav (ffmpeg) gives the same peaks as the ones written at finalize.
        var peaks = library.ReadPeaks(info.Id);
        Assert.Equal(peaks.Min, root.GetProperty("decoded_peaks").GetProperty("min").EnumerateArray().Select(e => e.GetDouble()));
        Assert.Equal(peaks.Max, root.GetProperty("decoded_peaks").GetProperty("max").EnumerateArray().Select(e => e.GetDouble()));
    }

    private const string Script = """
        import sys, json, os
        repo, track_id = sys.argv[1], sys.argv[2]
        sys.path.insert(0, repo)
        import numpy as np
        from stem_splitter.cache import StemCache, compute_peaks
        from stem_splitter.audio import decode
        cache = StemCache(os.environ["STEM_CACHE_DIR"], recent_use_seconds=0)
        info = cache.info(track_id)
        meta = cache.track_meta(track_id)
        total = 0.0
        for i in range(info["num_chunks"]):
            total += float(np.abs(cache.read_chunk(track_id, i).astype(np.float64)).sum())
        wav = decode(str(cache.source_path(track_id)))
        print(json.dumps({
            "listed": [t["id"] for t in cache.list_tracks()],
            "info": info,
            "pinned": cache.is_pinned(track_id),
            "kind": meta.get("kind"),
            "abs_sum": total,
            "decoded_peaks": compute_peaks(wav),
        }))
        """;
}
