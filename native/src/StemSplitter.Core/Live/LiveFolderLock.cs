using System.Diagnostics;
using System.Text.Json;
using StemSplitter.Core.Library;

namespace StemSplitter.Core.Live;

/// <summary>
/// The ownership signal of a <c>.live-*</c> folder: a <c>writer.lock</c> file inside it, with the same content and the
/// same heartbeat rule as a track's (<c>library-format.md</c>, writer.lock): the holder refreshes the file's modification
/// time every few seconds, and a lock older than the staleness limit is nobody's. The startup recovery pass in any
/// process (the app, the CLI host, the MCP server) skips a folder whose lock is live, so it never deletes or finalizes a
/// session another process is still writing. A lock whose holder's process no longer exists is stale at once, so a crash
/// followed by a quick restart is still recovered.
/// </summary>
internal sealed class LiveFolderLock : IDisposable
{
    private readonly string _path;
    private readonly string _token = Guid.NewGuid().ToString("N");
    private Timer? _heartbeat;
    private int _released;

    private LiveFolderLock(string path) => _path = path;

    /// <summary>How often the holder refreshes the lock (the contract says at least every 10 s).</summary>
    public static TimeSpan Heartbeat { get; } = TimeSpan.FromSeconds(5);

    /// <summary>Age past which a lock is stale.</summary>
    public static TimeSpan Stale { get; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Takes the lock of <paramref name="folder"/>, replacing a stale one. Null when another holder's lock is live.
    /// </summary>
    public static LiveFolderLock? TryAcquire(string folder)
    {
        string path = System.IO.Path.Combine(folder, LibraryFormat.LockFile);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var held = new LiveFolderLock(path);
            try
            {
                using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                {
                    JsonSerializer.Serialize(file, new
                    {
                        pid = Environment.ProcessId,
                        app = "stem-splitter",
                        started = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                        token = held._token,
                    });
                }
                held._heartbeat = new Timer(_ => held.Refresh(), null, Heartbeat, Heartbeat);
                return held;
            }
            catch (IOException) when (File.Exists(path))
            {
                if (IsLive(folder)) return null;
                // Stale: rename it away first, so of several processes taking it over only one succeeds.
                try { File.Move(path, $"{path}.stale.{Environment.ProcessId}.{Guid.NewGuid().ToString("N")[..8]}"); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
                RemoveGraves(folder);
            }
        }
        return null;
    }

    /// <summary>True when the folder has a <c>writer.lock</c> that someone is still holding.</summary>
    public static bool IsLive(string folder)
    {
        string path = System.IO.Path.Combine(folder, LibraryFormat.LockFile);
        try
        {
            if (!File.Exists(path)) return false;
            var age = DateTimeOffset.UtcNow - new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
            if (age > Stale) return false;
            // Same machine only (the library is local): a holder that is gone has left a lock nobody will refresh.
            return HolderAlive(path);
        }
        catch (IOException) { return true; } // cannot tell: assume held
        catch (UnauthorizedAccessException) { return true; }
    }

    private static bool HolderAlive(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(LibraryIo.ReadAllBytes(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("pid", out var p) || !p.TryGetInt32(out int pid)) return true;
            if (pid == Environment.ProcessId) return true;
            try
            {
                using var process = Process.GetProcessById(pid);
                return !process.HasExited;
            }
            catch (ArgumentException) { return false; } // no such process
            catch (InvalidOperationException) { return false; }
        }
        catch (JsonException) { return true; }
    }

    private static void RemoveGraves(string folder)
    {
        try
        {
            foreach (string grave in Directory.GetFiles(folder, LibraryFormat.LockFile + ".stale.*"))
                File.Delete(grave);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void Refresh()
    {
        try
        {
            if (Volatile.Read(ref _released) == 0 && File.Exists(_path))
                File.SetLastWriteTimeUtc(_path, DateTime.UtcNow);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Stops the heartbeat and removes the lock file.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _released, 1) != 0) return;
        _heartbeat?.Dispose();
        try { File.Delete(_path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
