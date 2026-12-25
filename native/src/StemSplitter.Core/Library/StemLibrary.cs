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
    private readonly ILibraryFiles _files;
    private bool _disposed;

    /// <summary>
    /// Opens (and creates, if missing) the library at <paramref name="root"/>, and finishes deletions that were interrupted.
    /// A format 3 library this version may not use opens too: it lists nothing or refuses writes (<see cref="Access"/>).
    /// </summary>
    public StemLibrary(string root, StemLibraryOptions? options = null, IClock? clock = null, ILogger<StemLibrary>? logger = null, ILibraryFiles? files = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        Root = Path.GetFullPath(root);
        Options = options ?? new StemLibraryOptions();
        _clock = clock ?? new SystemClock();
        _log = logger ?? NullLogger<StemLibrary>.Instance;
        _files = files ?? new PortableLibraryFiles();
        SongsRoot = Options.Layout == LibraryLayout.Shared ? Path.Combine(Root, LibraryFormat.SongsFolder) : Root;
        if (Options.Layout == LibraryLayout.Plain) Directory.CreateDirectory(Root);
        lock (_gate)
        {
            RefreshAccess();
            if (Access == LibraryAccess.ReadWrite) RemoveLeftovers();
            Rescan();
        }
    }

    /// <summary>The library root folder.</summary>
    public string Root { get; }

    /// <summary>The folder that holds the song folders: the root itself, or <c>songs/</c> in a format 3 library.</summary>
    public string SongsRoot { get; }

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

        /// <summary>The line to show, and the <c>song.json</c> it was read from.</summary>
        public (FileSig? Song, string Label)? Shown { get; set; }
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

    /// <summary>In a format 3 library only a song id; in a plain folder any harmless folder name.</summary>
    private bool IsValidId(string id) => Options.Layout == LibraryLayout.Shared ? SongIds.IsSong(id) :
        id.Length is > 0 and <= 200 && id[0] != '.'
        && id.IndexOfAny(new[] { '/', '\\', ':', '\0' }) < 0 && !id.Contains("..", StringComparison.Ordinal)
        && !id.Any(char.IsWhiteSpace);

    private string Dir(string id) => Path.Combine(SongsRoot, id);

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
        lock (_gate) return InfoOf(Meta(id));
    }

    /// <summary>The track's description, or null when it is not in the library.</summary>
    public TrackInfo? TryInfo(string id)
    {
        lock (_gate)
        {
            try { return InfoOf(Meta(id)); }
            catch (TrackNotFoundException) { return null; }
        }
    }

    /// <summary>
    /// Every song that is split at least in part, most recently used first. Added songs that are not split and songs made
    /// only of parts are left out (<see cref="Songs"/> has them): there is nothing here to play them with yet. Rescans the root, so tracks other processes made or deleted show up.
    /// </summary>
    public IReadOnlyList<TrackInfo> List()
    {
        lock (_gate)
        {
            Rescan();
            return _tracks.Values
                .OrderByDescending(t => UsedTime(t.Meta))
                .Select(t => InfoOf(t.Meta))
                .ToList();
        }
    }

    /// <summary>Picks up tracks other processes created or deleted and refreshes the rest.</summary>
    public void Rescan()
    {
        lock (_gate)
        {
            RefreshAccess();
            var found = new HashSet<string>(StringComparer.Ordinal);
            foreach (string name in SongFolders())
                if (TryMeta(name) is not null) found.Add(name); // else added, damaged, or a create in flight
            foreach (var gone in _tracks.Keys.Where(k => !found.Contains(k)).ToList()) Forget(gone);
        }
    }

    /// <summary>Names of the folders that can be songs. Nothing when this version may not read the library.</summary>
    private List<string> SongFolders()
    {
        if (Access is LibraryAccess.TooNew or LibraryAccess.Unreadable) return [];
        try
        {
            return Directory.EnumerateDirectories(SongsRoot).Select(f => Path.GetFileName(f)).Where(IsValidId).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Drops what is remembered about a song; a lock of ours that is still on disk stays ours.</summary>
    private void Forget(string id)
    {
        _tracks.Remove(id);
        if (_held.ContainsKey(id) && !File.Exists(LockPath(id))) _held.Remove(id);
    }

    /// <summary>Gives a song up altogether: its lock and what is remembered.</summary>
    private void LetGo(string id)
    {
        ReleaseLocked(id);
        _tracks.Remove(id);
    }

    private bool IsDeleted(string id) => File.Exists(Path.Combine(Dir(id), LibraryFormat.DeletedFile));

    private static FileSig? SigOf(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? new FileSig(info.LastWriteTimeUtc.Ticks, info.Length, info.CreationTimeUtc.Ticks) : null;
    }

    private (TrackMeta Meta, FileSig Sig)? LoadMeta(string id) => LoadMeta(id, out _);

    /// <summary>
    /// Reads <c>meta.json</c>. Null when there is no usable one; <paramref name="busy"/> is true when it is there but cannot
    /// be opened just now, which is neither missing nor damaged.
    /// </summary>
    private (TrackMeta Meta, FileSig Sig)? LoadMeta(string id, out bool busy)
    {
        busy = false;
        var folder = Dir(id);
        var path = Path.Combine(folder, LibraryFormat.MetaFile);
        try
        {
            if (SigOf(path) is not { } sig) return null;
            byte[] bytes = [];
            LibraryIo.Retry(() => bytes = LibraryIo.ReadAllBytes(path));
            var meta = TrackMeta.Parse(bytes, id);
            var stems = new FileInfo(Path.Combine(folder, LibraryFormat.StemsFile));
            return meta is not null && stems.Exists && stems.Length >= meta.StemsBytes ? (meta, sig) : null;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            busy = true;
            return null;
        }
    }

    private TrackMeta? TryMeta(string id)
    {
        try { return Meta(id); }
        catch (TrackNotFoundException) { return null; }
    }

    /// <summary>The track with the title to show: from <c>song.json</c> when there is one.</summary>
    private TrackInfo InfoOf(TrackMeta meta)
    {
        string path = Path.Combine(Dir(meta.Id), LibraryFormat.SongFile);
        var sig = SigOf(path);
        var state = _tracks.GetValueOrDefault(meta.Id);
        if (state?.Shown is { } shown && shown.Song == sig) return meta.ToInfo(shown.Label);
        System.Text.Json.Nodes.JsonObject? song = null;
        if (sig is not null && JsonFile.Read(path, out song) == JsonRead.Busy) return meta.ToInfo();
        string label = SongReader.LabelOf(meta.Id, song, meta);
        if (state is not null) state.Shown = (sig, label);
        return meta.ToInfo(label);
    }

    /// <summary>
    /// The track's meta. Re-read from disk unless this process is its writer (then the in-memory copy is
    /// authoritative). Caller holds the gate.
    /// </summary>
    private TrackMeta Meta(string id)
    {
        if (!IsValidId(id) || Access is LibraryAccess.TooNew or LibraryAccess.Unreadable) throw new TrackNotFoundException(id);
        if (IsDeleted(id))
        {
            LetGo(id); // gone for everybody: the folder follows in a moment
            throw new TrackNotFoundException(id);
        }
        if (_tracks.TryGetValue(id, out var state) && _held.ContainsKey(id)) return state.Meta;
        var loaded = LoadMeta(id, out bool busy);
        if (loaded is null)
        {
            if (busy && state is not null) return state.Meta;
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

    private double UsedTime(TrackMeta meta) => UsedTime(meta.Id, meta);

    private double UsedTime(string id, TrackMeta? meta)
    {
        var used = Path.Combine(Dir(id), LibraryFormat.UsedFile);
        try
        {
            if (File.Exists(used)) return (new DateTimeOffset(File.GetLastWriteTimeUtc(used), TimeSpan.Zero) - DateTimeOffset.UnixEpoch).TotalSeconds;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return meta?.LastUsed ?? 0;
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
            if (TryMeta(id) is null && !IsAdded(id)) throw new TrackNotFoundException(id);
            WriteUsed(id);
        }
    }

    private void WriteUsed(string id)
    {
        if (CanWrite()) WriteUsedIn(Dir(id));
    }

    private void WriteUsedIn(string folder)
    {
        var path = Path.Combine(folder, LibraryFormat.UsedFile);
        try
        {
            if (!File.Exists(path)) File.WriteAllBytes(path, Array.Empty<byte>());
            File.SetLastWriteTimeUtc(path, _clock.UtcNow.UtcDateTime);
        }
        catch (IOException) { /* best effort: use is advisory */ }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Full path of <c>source.&lt;ext&gt;</c>, the original file (which may be missing).</summary>
    public string SourcePath(string id)
    {
        lock (_gate)
        {
            var meta = TryMeta(id);
            if (meta is null && !IsAdded(id)) throw new TrackNotFoundException(id);
            string folder = Dir(id);
            JsonFile.Read(Path.Combine(folder, LibraryFormat.SongFile), out var song);
            return Path.Combine(folder, SongReader.FindOriginal(folder, song, meta)
                ?? "source" + (meta ?? throw new SongLibraryException(LibraryProblem.NoOriginal)).SourceExt);
        }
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
    /// Registers a new track (or returns the existing one). In a format 3 library the song is added first
    /// (<see cref="AddSong"/>), then split; in a plain folder the source is copied into the track folder.
    /// <c>stems.i16</c> is pre-allocated and <c>meta.json</c> is written last. A newly created track leaves this library
    /// holding its writer lock (<see cref="ReleaseWriter"/> gives it up).
    /// </summary>
    /// <remarks>
    /// A folder without <c>meta.json</c> is an added song, or one whose split failed. It is finished as it is and never
    /// deleted, whatever is in it. If another process is preparing the same track, its result is waited for and returned.
    /// </remarks>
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
            EnsureWritable();
            if (Has(track.Id)) return Info(track.Id);
        }
        if (Options.Layout == LibraryLayout.Shared)
            AddSong(new NewSong(track.Id, track.SourcePath, track.SongTitle ?? track.Title, track.Artist));

        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            lock (_gate)
                if (TryCreate(track) is { } info) return info;
            if (waited.Elapsed > Options.LockStale + Options.AddWait) throw new WriterLockHeldException(track.Id);
            Thread.Sleep(50); // outside the gate: everything else goes on
        }
    }

    /// <summary>One attempt, holding the gate. Null while another process is at this track, or a deleted one is still going.</summary>
    private TrackInfo? TryCreate(NewTrack track)
    {
        string id = track.Id, folder = Dir(id);
        if (IsDeleted(id)) return FinishDeletion(id) ? TryCreate(track) : null;
        if (TryMeta(id) is { } there) return InfoOf(there);
        bool made = false;
        if (!Directory.Exists(folder))
        {
            if (Options.Layout == LibraryLayout.Shared) throw new TrackNotFoundException(id); // removed again since it was added
            Directory.CreateDirectory(folder);
            made = true;
        }
        else if (!IsAdded(id) && GetLockState(id) == LockState.None && IsBrandNew(folder))
        {
            return null; // a create in flight that has not come to its lock
        }

        bool already = _held.ContainsKey(id) && GetLockState(id) == LockState.Mine;
        // The exclusive create of writer.lock is what settles two creators that both made the folder.
        if (!already && !TryCreateLock(id)) return null;
        StartHeartbeat();
        bool described = false;
        try
        {
            if (IsDeleted(id)) throw new TrackNotFoundException(id);
            if (LoadMeta(id, out bool busy) is { } finished) // somebody else was faster
            {
                _tracks[id] = new TrackState(finished.Meta, finished.Sig);
                if (!already) ReleaseLocked(id);
                return InfoOf(finished.Meta);
            }
            if (busy) throw new IOException($"meta.json of {id} cannot be opened just now");
            if (SongReader.MetaFormat(folder) > LibraryFormat.FormatVersion) throw new SongLibraryException(LibraryProblem.NewerSong);

            JsonFile.Read(Path.Combine(folder, LibraryFormat.SongFile), out var song);
            string? source = SongReader.FindOriginal(folder, song, null);
            if (source is null)
            {
                source = SourceNameFor(track.SourcePath);
                LibraryIo.CopyIn(_files, track.SourcePath, Path.Combine(folder, source));
            }

            long size = checked((long)track.Sources.Count * track.Channels * track.NumSamples * 2);
            if (_files.FreeBytes(folder) is { } free && free < size)
                throw new SongLibraryException(LibraryProblem.DiskFull, Math.Ceiling(size / 1e8) / 10);
            using (var stems = new FileStream(Path.Combine(folder, LibraryFormat.StemsFile), FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            {
                _files.MarkSparse(stems.SafeFileHandle);
                stems.SetLength(size);
            }
            if (track.Decoder is { } decoder) WriteDecoder(folder, decoder);

            var meta = TrackMeta.CreateNew(track, Path.GetExtension(source), UnixNow());
            _tracks[id] = new TrackState(meta, default);
            WriteUsed(id);
            SaveMeta(id);
            described = true;
            return InfoOf(meta);
        }
        catch when (!described)
        {
            _tracks.Remove(id);
            LibraryIo.TryDeleteFile(Path.Combine(folder, LibraryFormat.StemsFile));
            LibraryIo.TryDeleteFile(Path.Combine(folder, LibraryFormat.DecoderFile));
            if (made) LibraryIo.TryDeleteFile(Path.Combine(folder, LibraryFormat.UsedFile));
            ReleaseLocked(id);
            if (made) RemoveIfOnlySource(folder, id);
            throw;
        }
    }

    /// <summary>Takes back a plain folder this call made itself, if nobody has put anything else into it.</summary>
    private void RemoveIfOnlySource(string folder, string id)
    {
        try
        {
            if (Directory.EnumerateFileSystemEntries(folder).All(e => Path.GetFileName(e).StartsWith("source.", StringComparison.Ordinal)))
                LibraryIo.Discard(SongsRoot, folder, id);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private bool IsBrandNew(string folder)
    {
        try { return _clock.UtcNow - new DateTimeOffset(Directory.GetLastWriteTimeUtc(folder), TimeSpan.Zero) < Options.CreateGrace; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary><c>source</c> plus the extension in lower case, <c>.bin</c> when there is none.</summary>
    private static string SourceNameFor(string path)
    {
        string ext = FileNames.Suffix(path).ToLowerInvariant();
        return "source" + (ext.Length == 0 ? ".bin" : ext);
    }

    // ------------------------------------------------------------------------------ pinning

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
            _deletions?.Dispose();
            _deletions = null;
        }
    }
}
