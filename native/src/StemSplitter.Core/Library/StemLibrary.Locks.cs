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
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return TimeSpan.Zero; }
    }

    private static string? ReadToken(string path)
    {
        try
        {
            byte[] bytes = [];
            LibraryIo.Retry(() => bytes = LibraryIo.ReadAllBytes(path));
            using var doc = JsonDocument.Parse(bytes);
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
    /// Becomes the song's writer; also of an added song, which has no <c>meta.json</c> yet. False when another process holds
    /// a live lock. Re-entrant. Taking a free or stale lock re-reads <c>meta.json</c> first, since the previous holder may
    /// have committed flags.
    /// </summary>
    /// <exception cref="TrackNotFoundException">No such song, or it was deleted.</exception>
    /// <exception cref="SongLibraryException">The library may not be changed by this version.</exception>
    /// <exception cref="InvalidOperationException">The song may not: its <c>meta.json</c> is in a newer format.</exception>
    public bool AcquireWriter(string id)
    {
        lock (_gate)
        {
            EnsureWritable();
            var meta = TryMeta(id);
            if (meta is null && !IsAdded(id)) throw new TrackNotFoundException(id);
            if ((meta?.Format ?? SongReader.MetaFormat(Dir(id))) > LibraryFormat.FormatVersion) throw new InvalidOperationException(new SongLibraryException(LibraryProblem.NewerSong).Message);
            if (_held.ContainsKey(id))
            {
                if (GetLockState(id) == LockState.Mine) return true;
                _held.Remove(id);
            }
            if (!TryCreateLock(id)) return false;
            StartHeartbeat();
            if (IsDeleted(id))
            {
                LetGo(id);
                throw new TrackNotFoundException(id);
            }
            if (LoadMeta(id) is { } loaded) _tracks[id] = new TrackState(loaded.Meta, loaded.Sig);
            else if (meta is not null)
            {
                LetGo(id);
                throw new TrackNotFoundException(id);
            }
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
        if (!_held.Remove(id, out var token) || Access != LibraryAccess.ReadWrite) return;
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
            catch (UnauthorizedAccessException) when (File.Exists(path))
            {
                return false; // on Windows: somebody is just removing it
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
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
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
            LibraryIo.TryDeleteFile(grave);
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
        if (Access != LibraryAccess.ReadWrite) return;
        try { File.SetLastWriteTimeUtc(path, _clock.UtcNow.UtcDateTime); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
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
        LibraryIo.WriteAtomic(_files, path, state.Meta.Serialize());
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
}
