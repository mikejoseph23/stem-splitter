using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Library;
using StemSplitter.Platform;
using StemSplitter.Tests;

namespace StemSplitter.Core.Tests;

/// <summary>
/// The C# library and Python's <c>StemCache</c> sharing one root: one writes, the other reads and follows. A minimal
/// version; M8 owns the full one. Runs the repo's own <c>.venv</c> (read only) with <c>STEM_CACHE_DIR</c> pointing at a
/// temp folder, never the real library.
/// </summary>
[Slow]
public class CrossLanguageTests : IDisposable
{
    private const string Id = "cross-1";
    private const int Samples = 5000;
    private const int Chunk = 1000;
    private readonly TempDir _temp = new("stem-cross");

    public void Dispose() => _temp.Dispose();

    private string Root => _temp.Combine("lib");

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "stem_splitter", "cache.py"))) return dir.FullName;
        throw new DirectoryNotFoundException("the repo root (stem_splitter/cache.py) was not found above " + AppContext.BaseDirectory);
    }

    private static string Python()
    {
        var python = Path.Combine(RepoRoot(), ".venv", "bin", "python");
        if (!File.Exists(python)) throw new FileNotFoundException("the repo's .venv is missing; the cross-language tests need it", python);
        return python;
    }

    private ProcessStartInfo PythonStart(params string[] args)
    {
        var info = new ProcessStartInfo(Python()) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false };
        info.ArgumentList.Add("-I"); // isolated: no user site, no PYTHONPATH, no cwd on sys.path
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add(Script);
        info.ArgumentList.Add(RepoRoot());
        foreach (var a in args) info.ArgumentList.Add(a);
        info.Environment["STEM_CACHE_DIR"] = Root;
        info.Environment["PATH"] = "/usr/local/bin:/opt/homebrew/bin:/usr/bin:/bin";
        return info;
    }

    private JsonElement RunPython(params string[] args)
    {
        using var process = Process.Start(PythonStart(args))!;
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"python {string.Join(' ', args)} failed: {error}");
        return JsonDocument.Parse(output.Trim().Split('\n')[^1]).RootElement.Clone();
    }

    private static string Hash(float[] chunk)
    {
        var bytes = new byte[chunk.Length * 2];
        for (int i = 0; i < chunk.Length; i++) BitConverter.TryWriteBytes(bytes.AsSpan(i * 2, 2), Int16Pcm.ToInt16(chunk[i]));
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static float[] Formula(int seed, long start, int n) => LibraryKit.Stems(2, start, n, seed);

    [Fact]
    public void Python_reads_what_csharp_wrote_and_cannot_take_the_lock_until_csharp_lets_go()
    {
        using var library = new StemLibrary(Root);
        library.CreateTrack(LibraryKit.Track(Id, LibraryKit.WriteSource(_temp.Path, "x.bin", "x"), Samples, Chunk, title: "From C#"));
        library.WriteChunk(Id, 0, Formula(3, 0, Chunk));
        library.WriteChunk(Id, 1, Formula(3, 1000, Chunk));
        library.WritePeaks(Id, PeaksCalculator.Compute(new AudioBuffer(new float[] { 0.5f, -0.5f, 0.25f, 0.25f }, 2, 2)));

        var seen = RunPython("info", Id);
        var info = seen.GetProperty("info");
        Assert.Equal("From C#", info.GetProperty("title").GetString());
        Assert.Equal(new[] { true, true, false, false, false }, info.GetProperty("chunks_ready").EnumerateArray().Select(e => e.GetBoolean()).ToArray());
        Assert.Equal(2, seen.GetProperty("format").GetInt32());
        Assert.Equal("other", seen.GetProperty("lock_state").GetString()); // a live lock held by the C# side
        for (int i = 0; i < 2; i++) Assert.Equal(Hash(library.ReadChunk(Id, i)), seen.GetProperty("hashes")[i].GetString());
        Assert.Equal(JsonValueKind.Null, seen.GetProperty("hashes")[2].ValueKind);
        Assert.Equal(0.375, seen.GetProperty("peaks").GetProperty("max")[0].GetDouble());

        Assert.False(RunPython("acquire", Id).GetProperty("acquired").GetBoolean());

        library.ReleaseWriter(Id);
        var finished = RunPython("finish", Id, "3");
        Assert.True(finished.GetProperty("info").GetProperty("complete").GetBoolean());

        // and what Python committed is readable here, bit for bit with the formula both sides use
        Assert.True(library.Info(Id).Complete);
        for (int i = 2; i < 5; i++)
        {
            var expected = Formula(3, i * 1000L, 1000);
            var got = library.ReadChunk(Id, i);
            Assert.Equal(expected.Select(v => Int16Pcm.ToFloat(Int16Pcm.ToInt16(v))), got);
            Assert.Equal(Hash(got), RunPython("info", Id).GetProperty("hashes")[i].GetString());
        }
    }

    [Fact]
    public void Csharp_reads_a_track_python_created_including_its_lock_and_unknown_keys()
    {
        var created = RunPython("create", Id, "5", "2");
        Assert.Equal(Samples, created.GetProperty("info").GetProperty("num_samples").GetInt32());

        using var library = new StemLibrary(Root);
        var info = library.Info(Id);
        Assert.Equal("From Python", info.Title);
        Assert.Equal(new[] { true, true, false, false, false }, info.ChunksReady);
        Assert.Equal(TrackKind.File, info.Kind);
        Assert.Equal(LockState.None, library.GetLockState(Id)); // Python let go when it was done
        for (int i = 0; i < 2; i++)
            Assert.Equal(Formula(5, i * 1000L, 1000).Select(v => Int16Pcm.ToFloat(Int16Pcm.ToInt16(v))), library.ReadChunk(Id, i));
        Assert.True(library.HasPeaks(Id));
        Assert.Equal(created.GetProperty("peaks").GetProperty("max")[0].GetDouble(), library.ReadPeaks(Id).Max[0]);

        // C# finishes the track and Python sees it complete
        LibraryKit.Complete(library, Id, seed: 5);
        Assert.True(RunPython("info", Id).GetProperty("info").GetProperty("complete").GetBoolean());
    }

    [Fact]
    public void A_lock_held_by_python_blocks_csharp_and_frees_it_when_python_exits()
    {
        RunPython("create", Id, "5", "1");
        using var library = new StemLibrary(Root);

        using var python = Process.Start(PythonStart("hold", Id))!;
        Assert.StartsWith("READY True", python.StandardOutput.ReadLine());
        try
        {
            Assert.Equal(LockState.Other, library.GetLockState(Id));
            Assert.False(library.AcquireWriter(Id));
            Assert.Throws<WriterLockHeldException>(() => library.WriteChunk(Id, 4, Formula(5, 4000, 1000)));
        }
        finally
        {
            python.StandardInput.Close();
            python.WaitForExit();
        }
        Assert.Equal(LockState.None, library.GetLockState(Id)); // Python released it on a clean exit
        Assert.True(library.AcquireWriter(Id));
        Assert.Equal(new[] { 1, 2, 3, 4 }, library.MissingChunks(Id));
    }

    [Theory]
    [InlineData("stereo.wav")]
    [InlineData("stereo.mp3")]
    [InlineData("mono.wav")]
    [InlineData("rate48k.wav")]
    public void Decoding_gives_the_same_bytes_as_audio_py(string fixture)
    {
        var path = FfmpegFixtures.PathOf(fixture);
        var wav = new FfmpegDecoder(FfmpegFixtures.Locator, new SystemProcessRunner()).Decode(path, TestContext.Current.CancellationToken);
        var python = RunPython("decode", path);
        Assert.Equal(python.GetProperty("frames").GetInt64(), wav.Length);
        Assert.Equal(python.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(MemoryMarshal.AsBytes(wav.Data))));
    }

    [Fact]
    public void The_two_sides_hash_the_same_file_to_the_same_track_id()
    {
        var path = FfmpegFixtures.PathOf("stereo.wav");
        Assert.Equal(RunPython("id", path, "htdemucs").GetProperty("id").GetString(), StemLibrary.TrackIdForFile(path, "htdemucs"));
    }

    private const string Script = """
        import sys, json, hashlib, os, time
        repo, mode = sys.argv[1], sys.argv[2]
        sys.path.insert(0, repo)
        import numpy as np
        from stem_splitter.cache import StemCache, compute_peaks, float_to_int16, track_id_for_file

        def stems(seed, ns, start, n):
            idx = np.arange(start, start + n, dtype=np.int64)
            out = np.zeros((ns, 2, n), dtype=np.float32)
            for s in range(ns):
                for c in range(2):
                    out[s, c] = ((seed * 7 + s * 13 + c * 5 + idx) % 200 - 100).astype(np.float32) / np.float32(250)
            return out

        def emit(obj):
            print(json.dumps(obj), flush=True)

        if mode == "decode":
            from stem_splitter.audio import decode
            wav = decode(sys.argv[3])
            emit({"frames": int(wav.shape[1]), "sha256": hashlib.sha256(np.ascontiguousarray(wav).tobytes()).hexdigest()})
            sys.exit(0)
        if mode == "id":
            emit({"id": track_id_for_file(sys.argv[3], sys.argv[4])})
            sys.exit(0)

        cache = StemCache(os.environ["STEM_CACHE_DIR"], recent_use_seconds=0)
        track_id = sys.argv[3]

        if mode == "info":
            info = cache.info(track_id)
            meta = cache.track_meta(track_id)
            hashes = []
            for i, ready in enumerate(info["chunks_ready"]):
                hashes.append(hashlib.sha256(float_to_int16(cache.read_chunk(track_id, i)).tobytes()).hexdigest() if ready else None)
            peaks = cache.read_peaks(track_id) if cache.has_peaks(track_id) else None
            emit({"info": info, "format": meta.get("format", 1), "lock_state": cache.lock_state(track_id), "hashes": hashes, "peaks": peaks})
        elif mode == "acquire":
            emit({"acquired": cache.acquire_writer(track_id)})
        elif mode == "hold":
            ok = cache.acquire_writer(track_id)
            print("READY", ok, flush=True)
            sys.stdin.read()
            cache.close()
        elif mode == "finish":
            seed = int(sys.argv[4])
            assert cache.acquire_writer(track_id)
            for i in cache.missing_chunks(track_id):
                start, end = cache.chunk_bounds(track_id, i)
                cache.write_chunk(track_id, i, stems(seed, 2, start, end - start))
            cache.release_writer(track_id)
            emit({"info": cache.info(track_id)})
        elif mode == "create":
            seed, ready = int(sys.argv[4]), int(sys.argv[5])
            src = os.path.join(os.path.dirname(os.environ["STEM_CACHE_DIR"]), "from-python.bin")
            open(src, "wb").write(b"python")
            cache.create_track(track_id, title="From Python", model="htdemucs", sources=["drums", "bass"],
                               num_samples=5000, source_path=src, chunk_samples=1000)
            for i in range(ready):
                cache.write_chunk(track_id, i, stems(seed, 2, i * 1000, 1000))
            wav = np.zeros((2, 5000), dtype=np.float32)
            wav[0, :] = 0.5
            cache.write_peaks(track_id, compute_peaks(wav))
            cache.release_writer(track_id)
            emit({"info": cache.info(track_id), "peaks": cache.read_peaks(track_id)})
        """;
}
