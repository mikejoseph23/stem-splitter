using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace StemSplitter.Core.Library;

public sealed partial class StemLibrary
{
    // The writer lock, as docs/library-format.md describes it. The file's identity is a random token written into its
    // content (a stat identity such as an inode is not available on every OS); the file's modification time is the
    // heartbeat. Python never reads the content, so the extra key does no harm there.

    private readonly Dictionary<string, string> _held = new(StringComparer.Ordinal); // track id -> our token
    private Timer? _heartbeat;

    private string LockPath(string id) => Path.Combine(Dir(id), LibraryFormat.LockFile);

    /// <summary>Whether a track's writer lock is absent, ours, someone else's and live, or stale.</summary>
    public LockState GetLockState(string id)
    {
        lock (_gate)
        {
            var path = LockPath(id);
            if (!File.Exists(path)) return LockState.None;
            if (_held.TryGetValue(id, out var token) && ReadToken(path) == token) return LockState.Mine;
            return LockAge(path) > Options.LockStale ? LockState.Stale : LockState.Other;
        }
    }

    /// <summary>True when this library holds the track's writer lock and the lock file is still ours.</summary>
    public bool HoldsWriter(string id)
    {
        lock (_gate) return _held.ContainsKey(id) && GetLockState(id) == LockState.Mine;
    }

    private TimeSpan LockAge(string path)
    {
        try { return _clock.UtcNow - new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero); }
        catch (IOException) { return TimeSpan.Zero; }
    }

    private static string? ReadToken(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("token", out var t) && t.ValueKind == JsonValueKind.String
                ? t.GetString()
                : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Becomes the track's writer. False when another process holds a live lock. Re-entrant. Taking a free or stale
    /// lock re-reads <c>meta.json</c> first, since the previous holder may have committed flags.
    /// </summary>
    /// <exception cref="TrackNotFoundException">No such track.</exception>
    public bool AcquireWriter(string id)
    {
        lock (_gate)
        {
            var meta = Meta(id);
            if (meta.IsReadOnly)
                throw new InvalidOperationException($"{id} was written by a newer version of Stem Splitter and cannot be changed by this one");
            if (_held.ContainsKey(id))
            {
                if (GetLockState(id) == LockState.Mine) return true;
                _held.Remove(id);
            }
            if (!TryCreateLock(id)) return false;
            var loaded = LoadMeta(id);
            if (loaded is null)
            {
                ReleaseLocked(id);
                Forget(id);
                throw new TrackNotFoundException(id);
            }
            _tracks[id] = new TrackState(loaded.Value.Meta, loaded.Value.Sig);
            StartHeartbeat();
            return true;
        }
    }

    /// <summary>Gives the lock up (a no-op if this library does not hold it).</summary>
    public void ReleaseWriter(string id)
    {
        lock (_gate) ReleaseLocked(id);
    }

    private void ReleaseLocked(string id)
    {
        if (!_held.Remove(id, out var token)) return;
        var path = LockPath(id);
        try
        {
            if (ReadToken(path) == token) File.Delete(path); // never remove someone else's lock
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Exclusive-creates <c>writer.lock</c>, taking over a stale one. True when we hold it.</summary>
    private bool TryCreateLock(string id)
    {
        var path = LockPath(id);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var token = Guid.NewGuid().ToString("N");
            try
            {
                using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                {
                    var body = new
                    {
                        pid = Environment.ProcessId,
                        app = Options.AppName,
                        started = UnixNow(),
                        token,
                    };
                    JsonSerializer.Serialize(file, body);
                }
                File.SetLastWriteTimeUtc(path, _clock.UtcNow.UtcDateTime);
                _held[id] = token;
                return true;
            }
            catch (IOException) when (File.Exists(path))
            {
                if (!TakeOverStale(path)) return false;
            }
            catch (DirectoryNotFoundException)
            {
                throw new TrackNotFoundException(id);
            }
        }
        return false;
    }

    /// <summary>Removes <paramref name="path"/> if it is stale. True when the caller should try to create it again.</summary>
    private bool TakeOverStale(string path)
    {
        if (!File.Exists(path)) return true; // it just went away
        if (LockAge(path) <= Options.LockStale) return false;
        // Rename first: of several processes taking over, only one rename succeeds.
        var grave = $"{path}.stale.{Environment.ProcessId}.{Guid.NewGuid().ToString("N")[..8]}";
        try { File.Move(path, grave); }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return false; }
        try
        {
            if (LockAge(grave) <= Options.LockStale)
            {
                // We raced a fresh lock and moved it. Put it back if the name is free.
                try { File.Move(grave, path); }
                catch (IOException) { }
                return false;
            }
        }
        finally
        {
            try { File.Delete(grave); } catch (IOException) { }
        }
        return true;
    }

    /// <summary>Throws <see cref="WriterLockLostException"/> unless our lock file is still ours; refreshes it.</summary>
    private void AssertHeld(string id)
    {
        if (!_held.TryGetValue(id, out var token))
            throw new WriterLockLostException(id);
        var path = LockPath(id);
        if (ReadToken(path) != token)
        {
            _held.Remove(id);
            throw new WriterLockLostException(id);
        }
        try { File.SetLastWriteTimeUtc(path, _clock.UtcNow.UtcDateTime); }
        catch (IOException) { }
    }

    private void StartHeartbeat()
    {
        if (_heartbeat is not null || _disposed) return;
        _heartbeat = new Timer(_ => Heartbeat(), null, Options.LockHeartbeat, Options.LockHeartbeat);
    }

    /// <summary>Refreshes every held lock. Independent of chunk progress: a chunk can take longer than the staleness limit.</summary>
    private void Heartbeat()
    {
        lock (_gate)
        {
            if (_disposed) return;
            foreach (var id in _held.Keys.ToList())
            {
                try { AssertHeld(id); }
                catch (WriterLockLostException) { _log.LogWarning("writer lock for {Track} was taken over", id); }
            }
            if (_held.Count == 0)
            {
                _heartbeat?.Dispose();
                _heartbeat = null;
            }
        }
    }

    /// <summary>Refreshes the lock now and reports whether it is still ours (for tests and for callers that want to check).</summary>
    public bool RefreshWriter(string id)
    {
        lock (_gate)
        {
            try
            {
                AssertHeld(id);
                return true;
            }
            catch (WriterLockLostException)
            {
                return false;
            }
        }
    }

    /// <summary>Replaces <c>meta.json</c> atomically. Only the lock holder may.</summary>
    private void SaveMeta(string id)
    {
        AssertHeld(id);
        var path = Path.Combine(Dir(id), LibraryFormat.MetaFile);
        var state = _tracks[id];
        WriteFileAtomic(path, state.Meta.Serialize());
        try
        {
            var info = new FileInfo(path);
            state.Sig = new FileSig(info.LastWriteTimeUtc.Ticks, info.Length, info.CreationTimeUtc.Ticks);
        }
        catch (IOException)
        {
            state.Sig = default;
        }
    }

    /// <summary>Temp file in the same folder, flushed to disk, then renamed over the target.</summary>
    private static void WriteFileAtomic(string path, byte[] content)
    {
        var temp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid().ToString("N")[..8]}.tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(content);
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temp); } catch (IOException) { }
        }
    }
}
