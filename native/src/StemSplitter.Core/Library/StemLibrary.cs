using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Library;

/// <summary>
/// The stem library on disk: one folder per track under one root, shared with the web version. The rules are
/// <c>docs/library-format.md</c>; <c>stem_splitter/cache.py</c> is the Python counterpart and the two read and write each
/// other's tracks. Safe to share between threads, and between processes as the format describes.
/// </summary>
/// <remarks>
/// Only the holder of a track's <c>writer.lock</c> writes samples or replaces <c>meta.json</c>. Everything else
/// (<c>used</c>, <c>peaks.json</c>, reading) needs no lock. This type owns a heartbeat timer that keeps held locks
/// fresh whether or not chunks are progressing; dispose it to release them.
/// </remarks>
public sealed partial class StemLibrary : IDisposable
{
    private readonly object _gate = new();
    private readonly IClock _clock;
    private readonly ILogger _log;
    private readonly Dictionary<string, TrackState> _tracks = new(StringComparer.Ordinal);
    private bool _disposed;

    /// <summary>Opens (and creates, if missing) the library at <paramref name="root"/>.</summary>
    public StemLibrary(string root, StemLibraryOptions? options = null, IClock? clock = null, ILogger<StemLibrary>? logger = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        Root = Path.GetFullPath(root);
        Options = options ?? new StemLibraryOptions();
        _clock = clock ?? new SystemClock();
        _log = logger ?? NullLogger<StemLibrary>.Instance;
        Directory.CreateDirectory(Root);
        Rescan();
    }

    /// <summary>The library root folder.</summary>
    public string Root { get; }

    /// <summary>The settings this library runs with.</summary>
    public StemLibraryOptions Options { get; }

    private sealed class TrackState
    {
        public TrackState(TrackMeta meta, FileSig sig)
        {
            Meta = meta;
            Sig = sig;
        }

        public TrackMeta Meta { get; set; }
        public FileSig Sig { get; set; }
    }

    private readonly record struct FileSig(long ModifiedTicks, long Length, long CreatedTicks);

    // ----------------------------------------------------------------------------------------------- ids

    /// <summary>Track id from a full SHA-256 hex digest: its first 16 characters, <c>-</c>, the model id.</summary>
    public static string MakeTrackId(string sha256Hex, string model) =>
        $"{sha256Hex[..LibraryFormat.IdHashChars].ToLowerInvariant()}-{model}";

    /// <summary>Track id for the bytes of a file (hashed as a stream, so large files are fine).</summary>
    public static string TrackIdForFile(string path, string model)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
        return MakeTrackId(Convert.ToHexStringLower(SHA256.HashData(stream)), model);
    }

    /// <summary>Id for a captured live session: <c>live</c>, 12 random hex characters, <c>-</c>, the model id.</summary>
    public static string NewCaptureTrackId(string model) =>
        $"live{RandomNumberGenerator.GetHexString(LibraryFormat.CaptureIdChars, lowercase: true)}-{model}";

    private static bool IsValidId(string id) =>
        id.Length is > 0 and <= 200 && id[0] != '.'
        && id.IndexOfAny(new[] { '/', '\\', ':', '\0' }) < 0 && !id.Contains("..", StringComparison.Ordinal)
        && !id.Any(char.IsWhiteSpace);

    private string Dir(string id) => Path.Combine(Root, id);

    private double UnixNow() => (_clock.UtcNow - DateTimeOffset.UnixEpoch).TotalSeconds;

    // ------------------------------------------------------------------------------------- discovery

    /// <summary>True when a usable track with this id is in the library.</summary>
    public bool Has(string id)
    {
        lock (_gate)
        {
            try
            {
                Meta(id);
                return true;
            }
            catch (TrackNotFoundException)
            {
                return false;
            }
        }
    }

    /// <summary>The track's description, with fresh ready flags.</summary>
    /// <exception cref="TrackNotFoundException">No such track.</exception>
    public TrackInfo Info(string id)
    {
        lock (_gate) return Meta(id).ToInfo();
    }

    /// <summary>The track's description, or null when it is not in the library.</summary>
    public TrackInfo? TryInfo(string id)
    {
        lock (_gate)
        {
            try { return Meta(id).ToInfo(); }
            catch (TrackNotFoundException) { return null; }
        }
    }

    /// <summary>Every track, most recently used first. Rescans the root, so tracks other processes made or deleted show up.</summary>
    public IReadOnlyList<TrackInfo> List()
    {
        lock (_gate)
        {
            Rescan();
            return _tracks.Values
                .OrderByDescending(t => UsedTime(t.Meta))
                .Select(t => t.Meta.ToInfo())
                .ToList();
        }
    }

    /// <summary>Picks up tracks other processes created or deleted and refreshes the rest.</summary>
    public void Rescan()
    {
        lock (_gate)
        {
            var found = new HashSet<string>(StringComparer.Ordinal);
            IEnumerable<string> folders;
            try { folders = Directory.EnumerateDirectories(Root).ToList(); }
            catch (IOException) { folders = Array.Empty<string>(); }
            foreach (var folder in folders)
            {
                var name = Path.GetFileName(folder);
                if (name.StartsWith('.')) continue;
                try
                {
                    Meta(name);
                    found.Add(name);
                }
                catch (TrackNotFoundException) { /* debris or a create in flight */ }
            }
            foreach (var gone in _tracks.Keys.Where(k => !found.Contains(k)).ToList()) Forget(gone);
        }
    }

    private void Forget(string id)
    {
        _tracks.Remove(id);
        _held.Remove(id);
    }

    private (TrackMeta Meta, FileSig Sig)? LoadMeta(string id)
    {
        var folder = Dir(id);
        var path = Path.Combine(folder, LibraryFormat.MetaFile);
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) return null;
                var sig = new FileSig(info.LastWriteTimeUtc.Ticks, info.Length, info.CreationTimeUtc.Ticks);
                var meta = TrackMeta.Parse(File.ReadAllBytes(path), id);
                if (meta is null || !File.Exists(Path.Combine(folder, LibraryFormat.StemsFile))) return null;
                return (meta, sig);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
            {
                return null;
            }
            catch (IOException) when (attempt < 2)
            {
                Thread.Sleep(5); // a replace in flight on a platform that does not allow reading through it
            }
            catch (IOException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// The track's meta. Re-read from disk unless this process is its writer (then the in-memory copy is
    /// authoritative). Caller holds the gate.
    /// </summary>
    private TrackMeta Meta(string id)
    {
        if (!IsValidId(id)) throw new TrackNotFoundException(id);
        if (_tracks.TryGetValue(id, out var state) && _held.ContainsKey(id)) return state.Meta;
        var loaded = LoadMeta(id);
        if (loaded is null)
        {
            Forget(id);
            throw new TrackNotFoundException(id);
        }
        if (state is null)
        {
            _tracks[id] = state = new TrackState(loaded.Value.Meta, loaded.Value.Sig);
        }
        else if (state.Sig != loaded.Value.Sig || !SameSharedFields(state.Meta, loaded.Value.Meta))
        {
            // The stamp alone is not enough: two writes in one clock tick (about 16 ms on Windows, 2 s on FAT) leave the same
            // modified time, and a flag turning true keeps the file the same length, so a reader could keep the old flags
            // for good. The file was read and parsed anyway; what it says about the shared fields wins.
            state.Meta = loaded.Value.Meta;
            state.Sig = loaded.Value.Sig;
        }
        return state.Meta;
    }

    /// <summary>The fields another process changes while this one reads: which chunks are ready, and the pin.</summary>
    private static bool SameSharedFields(TrackMeta a, TrackMeta b) =>
        a.Pinned == b.Pinned && a.ChunksReady.AsSpan().SequenceEqual(b.ChunksReady);

    private double UsedTime(TrackMeta meta)
    {
        var used = Path.Combine(Dir(meta.Id), LibraryFormat.UsedFile);
        try
        {
            if (File.Exists(used)) return (new DateTimeOffset(File.GetLastWriteTimeUtc(used), TimeSpan.Zero) - DateTimeOffset.UnixEpoch).TotalSeconds;
        }
        catch (IOException) { }
        return meta.LastUsed;
    }

    /// <summary>When the track was last used: its <c>used</c> file's modification time, else <c>last_used</c> from <c>meta.json</c>.</summary>
    public DateTimeOffset LastUsed(string id)
    {
        lock (_gate) return DateTimeOffset.UnixEpoch + TimeSpan.FromSeconds(UsedTime(Meta(id)));
    }

    /// <summary>Marks the track as just used: touches its <c>used</c> file (never <c>meta.json</c>).</summary>
    public void Touch(string id)
    {
        lock (_gate)
        {
            var meta = Meta(id);
            WriteUsed(meta.Id);
        }
    }

    private void WriteUsed(string id)
    {
        var path = Path.Combine(Dir(id), LibraryFormat.UsedFile);
        try
        {
            if (!File.Exists(path)) File.WriteAllBytes(path, Array.Empty<byte>());
            File.SetLastWriteTimeUtc(path, _clock.UtcNow.UtcDateTime);
        }
        catch (IOException) { /* best effort: use is advisory */ }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Full path of <c>source.&lt;ext&gt;</c>, the original file.</summary>
    public string SourcePath(string id)
    {
        lock (_gate) return Path.Combine(Dir(id), "source" + Meta(id).SourceExt);
    }

    /// <summary>True when every chunk is separated.</summary>
    public bool IsComplete(string id)
    {
        lock (_gate) return Meta(id).IsComplete;
    }

    /// <summary>Indexes of chunks not separated yet, ascending.</summary>
    public IReadOnlyList<int> MissingChunks(string id)
    {
        lock (_gate)
        {
            var ready = Meta(id).ChunksReady;
            var missing = new List<int>();
            for (int i = 0; i < ready.Length; i++) if (!ready[i]) missing.Add(i);
            return missing;
        }
    }

    /// <summary><c>[start, end)</c> in samples for a chunk.</summary>
    public (long Start, long End) ChunkBounds(string id, int index)
    {
        lock (_gate) return Meta(id).Bounds(index);
    }

    /// <summary>The raw <c>meta.json</c> as JSON text, including <c>kind</c>, <c>pinned</c> and any keys this version does not know.</summary>
    public string RawMeta(string id)
    {
        lock (_gate) return Meta(id).Raw.ToJsonString();
    }

    // -------------------------------------------------------------------------------------- creation

    /// <summary>
    /// Registers a new track (or returns the existing one). Copies the source file into the track folder and
    /// pre-allocates <c>stems.i16</c>; <c>meta.json</c> is written last, so a half-created folder is invisible to a
    /// scan. A newly created track leaves this library holding its writer lock (<see cref="ReleaseWriter"/> gives it up).
    /// </summary>
    public TrackInfo CreateTrack(NewTrack track)
    {
        ArgumentNullException.ThrowIfNull(track);
        if (!IsValidId(track.Id)) throw new ArgumentException($"not a valid track id: {track.Id}", nameof(track));
        if (track.NumSamples <= 0) throw new ArgumentException("cannot store an empty track", nameof(track));
        if (track.ChunkSamples <= 0) throw new ArgumentException("chunk_samples must be positive", nameof(track));
        if (track.Sources.Count == 0) throw new ArgumentException("a track needs at least one stem", nameof(track));
        if (track.Channels <= 0 || track.SampleRate <= 0) throw new ArgumentException("channels and sample rate must be positive", nameof(track));

        lock (_gate)
        {
            if (Has(track.Id)) return Info(track.Id);
            var folder = Dir(track.Id);
            if (Directory.Exists(folder))
            {
                if (AwaitForeignCreate(track.Id)) return Info(track.Id);
                DeleteFolder(folder); // leftover from an interrupted create
            }
            Directory.CreateDirectory(folder);

            bool locked = false;
            try
            {
                // The exclusive create of writer.lock is what settles two creators that both made the folder.
                if (!TryCreateLock(track.Id))
                {
                    if (AwaitForeignCreate(track.Id)) return Info(track.Id);
                    throw new WriterLockHeldException(track.Id);
                }
                locked = true;

                var ext = FileNames.Suffix(track.SourcePath).ToLowerInvariant();
                if (ext.Length == 0) ext = ".bin";
                var sourceTemp = Path.Combine(folder, $"source{ext}.tmp");
                File.Copy(track.SourcePath, sourceTemp, overwrite: true);
                File.Move(sourceTemp, Path.Combine(folder, "source" + ext), overwrite: true);

                using (var stems = new FileStream(Path.Combine(folder, LibraryFormat.StemsFile), FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                    stems.SetLength(checked((long)track.Sources.Count * track.Channels * track.NumSamples * 2));

                var meta = TrackMeta.CreateNew(track, ext, UnixNow());
                _tracks[track.Id] = new TrackState(meta, default);
                WriteUsed(track.Id);
                SaveMeta(track.Id);
                StartHeartbeat();
                return meta.ToInfo();
            }
            catch
            {
                if (locked)
                {
                    ReleaseLocked(track.Id);
                    Forget(track.Id);
                    DeleteFolder(folder);
                }
                throw;
            }
        }
    }

    /// <summary>
    /// The folder exists but has no readable <c>meta.json</c>. Waits for a creator that is still at it: true once
    /// <c>meta.json</c> appears; false when no live creator is evident (no lock and the folder is not brand new, or
    /// the lock is stale).
    /// </summary>
    private bool AwaitForeignCreate(string id)
    {
        var folder = Dir(id);
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (waited.Elapsed < Options.LockStale)
        {
            var loaded = LoadMeta(id);
            if (loaded is not null) return true;
            switch (GetLockState(id))
            {
                case LockState.Stale:
                    return false;
                case LockState.None:
                    try
                    {
                        var age = _clock.UtcNow - new DateTimeOffset(Directory.GetLastWriteTimeUtc(folder), TimeSpan.Zero);
                        if (age >= Options.CreateGrace) return false;
                    }
                    catch (IOException) { return false; }
                    break;
            }
            Thread.Sleep(50);
        }
        return false;
    }

    private static void DeleteFolder(string folder)
    {
        try { Directory.Delete(folder, recursive: true); }
        catch (IOException) { /* ignore_errors, as cache.py */ }
        catch (UnauthorizedAccessException) { }
    }

    // ------------------------------------------------------------------------------ pinning, delete

    /// <summary>
    /// Pins or unpins a track (a pinned track is never evicted). Takes the writer lock briefly, since it rewrites
    /// <c>meta.json</c>.
    /// </summary>
    /// <exception cref="WriterLockHeldException">Another process is separating the track.</exception>
    public void SetPinned(string id, bool pinned)
    {
        lock (_gate)
        {
            Meta(id);
            bool already = _held.ContainsKey(id);
            if (!AcquireWriter(id)) throw new WriterLockHeldException(id);
            try
            {
                var meta = Meta(id);
                meta.SetPinned(pinned);
                SaveMeta(id);
            }
            finally
            {
                if (!already) ReleaseLocked(id);
            }
        }
    }

    /// <summary>Removes the track's folder. Allowed at any time; a writer or follower elsewhere drops the track when its folder vanishes.</summary>
    public void Delete(string id)
    {
        lock (_gate)
        {
            Meta(id);
            Forget(id); // drops our lock record; the folder goes with the file
            DeleteFolder(Dir(id));
        }
    }

    /// <summary>Sum of the file sizes in the track's folder.</summary>
    public long TrackBytes(string id)
    {
        long total = 0;
        try
        {
            foreach (var file in new DirectoryInfo(Dir(id)).EnumerateFiles())
            {
                try { total += file.Length; }
                catch (IOException) { }
            }
        }
        catch (IOException) { }
        return total;
    }

    /// <summary>Total size of every track in the library.</summary>
    public long TotalBytes()
    {
        lock (_gate) return _tracks.Keys.Sum(TrackBytes);
    }

    /// <summary>Releases every writer lock and stops the heartbeat.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var id in _held.Keys.ToList()) ReleaseLocked(id);
            _heartbeat?.Dispose();
            _heartbeat = null;
        }
    }
}
