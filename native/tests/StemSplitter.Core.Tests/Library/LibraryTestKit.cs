using StemSplitter.Core.Library;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Tests;

/// <summary>A temporary folder that goes away with the test.</summary>
internal sealed class TempDir : IDisposable
{
    public TempDir(string prefix = "stem-lib") => Path = Directory.CreateTempSubdirectory(prefix).FullName;

    public string Path { get; }

    public string Combine(params string[] parts) => System.IO.Path.Combine(new[] { Path }.Concat(parts).ToArray());

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Small deterministic tracks and libraries for the library and job tests.</summary>
internal static class LibraryKit
{
    public static readonly string[] Sources = { "drums", "bass" };

    /// <summary>Opens a library; pass a manual clock to make staleness and recent use exact.</summary>
    public static StemLibrary Open(string root, ManualClock? clock = null, StemLibraryOptions? options = null) =>
        new(root, options, clock);

    /// <summary>Writes a small file whose bytes depend on <paramref name="seed"/>, so each gets its own track id.</summary>
    public static string WriteSource(string folder, string name, string content)
    {
        var path = System.IO.Path.Combine(folder, name);
        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>Planar float32 [stems][2][n] with values a function of (stem, channel, absolute sample, seed); |v| &lt;= 0.4.</summary>
    public static float[] Stems(int stems, long start, int n, int seed)
    {
        var data = new float[stems * 2 * n];
        for (int s = 0; s < stems; s++)
            for (int c = 0; c < 2; c++)
                for (int i = 0; i < n; i++)
                    data[(s * 2 + c) * n + i] = Value(seed, s, c, start + i);
        return data;
    }

    public static float Value(int seed, int stem, int channel, long sample) =>
        (((seed * 7 + stem * 13 + channel * 5 + sample) % 200) - 100) / 250f;

    public static NewTrack Track(string id, string sourcePath, long samples = 5000, int chunk = 1000, string title = "Test",
        TrackKind kind = TrackKind.File, bool pinned = false) =>
        new(id, title, "htdemucs", Sources, samples, sourcePath, chunk, kind, pinned);

    /// <summary>Writes every missing chunk with <see cref="Stems"/> and releases the lock (the last write does).</summary>
    public static void Complete(StemLibrary library, string id, int seed = 1)
    {
        foreach (int i in library.MissingChunks(id))
        {
            var (start, end) = library.ChunkBounds(id, i);
            library.WriteChunk(id, i, Stems(library.Info(id).Sources.Count, start, (int)(end - start), seed));
        }
    }

    /// <summary>Creates a track of the given size and finishes it, so no writer lock is left.</summary>
    public static TrackInfo MakeComplete(StemLibrary library, string dir, string id, long samples = 5000, int chunk = 1000, bool pinned = false, int seed = 1)
    {
        var source = WriteSource(dir, id + ".bin", id);
        var info = library.CreateTrack(Track(id, source, samples, chunk, pinned: pinned));
        Complete(library, id, seed);
        return info;
    }

    public static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(System.IO.Path.Combine(to, System.IO.Path.GetRelativePath(from, dir)));
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, System.IO.Path.Combine(to, System.IO.Path.GetRelativePath(from, file)), overwrite: true);
    }
}
