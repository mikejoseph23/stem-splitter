using System.Diagnostics;
using System.Text.Json;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Jobs;
using StemSplitter.Core.Library;

namespace StemSplitter.Conformance;

/// <summary>An engine under test: a separator over one window model, and the real decoder.</summary>
internal sealed record EngineRig(string Label, ISeparator Separator, IAudioDecoder Decoder);

/// <summary>
/// The slow-lane checks that every installed engine must pass the same way (M8). The Python engine runs them from
/// <c>StemSplitter.Core.Tests</c>, the native engine from <c>StemSplitter.Engine.Native.Tests</c>.
/// </summary>
internal static class EngineChecks
{
    /// <summary>Samples in the 60 second clips.</summary>
    public const long ClipSamples = 60 * 44100;

    /// <summary>
    /// Decode, split and store the first minute of each test song through the job manager. The stems add back up to the
    /// original, and a second submit is an instant cache hit (no decode, no separation, no new events), also from a
    /// second library instance on the same folder.
    /// </summary>
    public static void EachTrackSplitsStoresAndHitsTheCache(EngineRig rig, Action<string> say, double minSumVersusMixDb)
    {
        for (int number = 1; number <= 3; number++)
        {
            string clip = Clips.First(number);
            using var temp = new TempFolder();
            string root = Path.Combine(temp.Path, "library");

            var separator = new CountingSeparator(rig.Separator);
            var decoder = new CountingDecoder(rig.Decoder);
            using var library = new StemLibrary(root);
            var first = Runs.Split(library, separator, decoder, clip);

            var info = first.Info;
            Assert.True(info.Complete);
            Assert.Equal(ClipSamples, info.NumSamples);
            Assert.Equal(6, info.NumChunks);
            Assert.Equal(["drums", "bass", "other", "vocals"], info.Sources);
            Assert.Equal(6, separator.Count);
            Assert.Equal(1, decoder.Count);
            Assert.True(library.HasPeaks(info.Id));
            Assert.Equal(Enumerable.Range(0, 6), first.Events.Where(e => e.Type == JobEventType.ChunkReady).Select(e => e.Index!.Value).Order());
            Assert.Equal(1, first.Events.Count(e => e.Type == JobEventType.Done));
            var raw = Enumerable.Range(0, 6).Select(i => Measure.RawChunkHash(root, info.Id, library, i)).ToArray();

            var mix = rig.Decoder.Decode(clip);
            double sumDb = Measure.SumOfStemsVersusMix(library, info.Id, mix);
            say($"[{rig.Label}] track {number}: 60 s in {first.TotalSeconds:0.00} s ({first.Realtime:0.0}x), first chunk {first.FirstChunkSeconds:0.00} s, stems sum to the mix at {sumDb:0.0} dB SNR");
            Assert.True(sumDb >= minSumVersusMixDb, $"track {number}: the stems add back to the mix at only {sumDb:0.0} dB (wanted {minSumVersusMixDb})");

            // The second run: the same library instance, and a new one on the same folder.
            var separator2 = new CountingSeparator(rig.Separator);
            var decoder2 = new CountingDecoder(rig.Decoder);
            var clock = Stopwatch.StartNew();
            var again = Runs.Split(library, separator2, decoder2, clip);
            double hit = clock.Elapsed.TotalSeconds;
            using var reopened = new StemLibrary(root);
            var third = Runs.Split(reopened, separator2, decoder2, clip);
            say($"[{rig.Label}] track {number}: second run {hit * 1000:0} ms, from a reopened library {third.TotalSeconds * 1000:0} ms");
            Assert.Equal(0, separator2.Count);
            Assert.Equal(0, decoder2.Count);
            Assert.Empty(again.Events);
            Assert.Empty(third.Events);
            Assert.True(hit < 1.0, $"a cache hit took {hit:0.00} s");
            Assert.Equal(info.Id, again.Info.Id);
            Assert.Equal(raw, Enumerable.Range(0, 6).Select(i => Measure.RawChunkHash(root, info.Id, library, i)));
        }
    }

    /// <summary>
    /// The Python engine (<c>library_peer.py split</c>, the real model on MPS) separates the first three chunks of a
    /// minute of <c>1.m4a</c>; this engine finishes the track from the stored source; Python also does the whole track
    /// alone as the reference. Returns where the finished track and the reference live, for the caller's quality check.
    /// </summary>
    public static ResumeOutcome PythonStartsAndThisEngineFinishes(EngineRig rig, string libraryRoot, string referenceRoot, Action<string> say)
    {
        string clip = Clips.First(1);
        var python = Peer.Python(libraryRoot);

        var reference = Peer.Python(referenceRoot).Run("split", "root", referenceRoot, "source", clip);
        string id = reference.First(e => e.GetProperty("event").GetString() == "created").GetProperty("id").GetString()!;
        var timing = reference.First(e => e.GetProperty("event").GetString() == "timing");
        say($"[{rig.Label}] reference: Python alone, 60 s in {timing.GetProperty("total_seconds").GetDouble():0.00} s");

        python.Run("split", "root", libraryRoot, "source", clip, "ready", "0-2");
        using var library = new StemLibrary(libraryRoot);
        var half = library.Info(id);
        Assert.Equal([true, true, true, false, false, false], half.ChunksReady);
        Assert.Equal(LockState.None, library.GetLockState(id));
        var before = Enumerable.Range(0, 3).Select(i => Measure.RawChunkHash(libraryRoot, id, library, i)).ToArray();

        var separator = new CountingSeparator(rig.Separator);
        var run = Runs.Resume(library, separator, new CountingDecoder(rig.Decoder), id);
        say($"[{rig.Label}] this engine finished the other 30 s in {run.TotalSeconds:0.00} s");

        Assert.True(run.Info.Complete);
        Assert.Equal([3, 4, 5], separator.Chunks.Order()); // only what was missing
        Assert.Equal([3, 4, 5], run.Events.Where(e => e.Type == JobEventType.ChunkReady).Select(e => e.Index!.Value).Order());
        Assert.Equal(before, Enumerable.Range(0, 3).Select(i => Measure.RawChunkHash(libraryRoot, id, library, i))); // Python's chunks untouched
        Assert.Equal(LockState.None, library.GetLockState(id));
        return new ResumeOutcome(id, libraryRoot, referenceRoot);
    }

    /// <summary>One whole song (<c>1.m4a</c>, 339 s) through decode, separation and storage, timed; the numbers go to a JSON file.</summary>
    public static SplitRun BenchmarkWholeSong(EngineRig rig, Action<string> say, string fileLabel = "1.m4a")
    {
        string song = Repo.TestTrack(1);
        using var temp = new TempFolder();
        using var library = new StemLibrary(Path.Combine(temp.Path, "library"));
        var run = Runs.Split(library, rig.Separator, rig.Decoder, song);

        string config =
#if DEBUG
            "Debug";
#else
            "Release";
#endif
        var load = Uptime();
        var record = new
        {
            engine = rig.Label,
            config,
            file = fileLabel,
            audio_seconds = run.AudioSeconds,
            submit_returned_seconds = run.SubmitSeconds,
            first_chunk_seconds = run.FirstChunkSeconds,
            total_seconds = run.TotalSeconds,
            realtime = run.Realtime,
            chunks = run.Info.NumChunks,
            load_average = load,
            machine = Environment.MachineName,
            utc = DateTimeOffset.UtcNow.ToString("O"),
        };
        string dir = Path.Combine(Repo.Native, "artifacts", "bench");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, $"m8-{rig.Label}-{config.ToLowerInvariant()}-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(record, new JsonSerializerOptions { WriteIndented = true }));
        say($"[{rig.Label}/{config}] {fileLabel}: {run.AudioSeconds:0} s of audio in {run.TotalSeconds:0.00} s = {run.Realtime:0.0}x realtime, first chunk {run.FirstChunkSeconds:0.00} s (decode of the whole file done by {run.SubmitSeconds:0.00} s), load average {load}");
        return run;
    }

    private static string Uptime()
    {
        try
        {
            var info = new ProcessStartInfo("/usr/bin/uptime") { RedirectStandardOutput = true, UseShellExecute = false };
            using var process = Process.Start(info)!;
            string text = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            int at = text.IndexOf("load average", StringComparison.Ordinal);
            return at >= 0 ? text[(at + "load averages: ".Length)..].Trim() : text.Trim();
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { return "unknown"; }
    }
}

internal sealed record ResumeOutcome(string Id, string LibraryRoot, string ReferenceRoot)
{
    public string StemsFile(string root) => Path.Combine(root, Id, LibraryFormat.StemsFile);
}

/// <summary>A temporary folder that goes away with the test.</summary>
internal sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("stem-m8").FullName;

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
