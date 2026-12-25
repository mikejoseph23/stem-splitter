using Microsoft.Extensions.Logging;

namespace StemSplitter.Core.Library;

public sealed partial class StemLibrary
{
    // Deleting and cleaning up. A song's folder is never deleted where it stands: it is renamed to .trash-* first, which
    // either happens or does not, and only then removed.

    private static readonly TimeSpan LeftoverAge = TimeSpan.FromDays(1);
    private readonly Dictionary<string, DateTime> _doomed = new(StringComparer.Ordinal); // deleted songs whose folder is still there, and when to try
    private Timer? _deletions;

    /// <summary>Tests only: runs between renaming a folder that is cleaned up and the last look inside it.</summary>
    internal Action<string>? BeforeLastLook { get; set; }

    private TimeSpan DeleteGrace => Options.DeleteGrace ?? (Options.Layout == LibraryLayout.Shared ? TimeSpan.FromSeconds(3) : TimeSpan.Zero);

    /// <summary>
    /// Deletes a song. Allowed at any time, also while it is split or played here or in another app: the song is gone at
    /// once for everybody, and its folder follows when all have had time to close their files (at once in a plain folder).
    /// If the folder cannot go yet, it is tried again later and at the next start.
    /// </summary>
    public void Delete(string id)
    {
        lock (_gate)
        {
            EnsureWritable();
            if (TryMeta(id) is null && !IsAdded(id)) throw new TrackNotFoundException(id);
            string marker = Path.Combine(Dir(id), LibraryFormat.DeletedFile);
            try
            {
                CreateEmpty(marker);
                File.SetLastWriteTimeUtc(marker, _clock.UtcNow.UtcDateTime);
            }
            catch (Exception e) when (e is DirectoryNotFoundException or FileNotFoundException) { } // somebody else just removed it
            LetGo(id);
            if (DeleteGrace > TimeSpan.Zero) DeleteLater(id, DeleteGrace);
            else if (!FinishDeletion(id)) DeleteLater(id, Options.DeleteRetry);
        }
    }

    /// <summary>Renames and removes the folder of a song marked as deleted. False when that is refused; it then stays marked.</summary>
    private bool FinishDeletion(string id)
    {
        if (!IsDeleted(id)) return true;
        string? trash;
        try { trash = LibraryIo.MoveToTrash(SongsRoot, Dir(id), id); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        if (trash is null) return true;
        if (!File.Exists(Path.Combine(trash, LibraryFormat.DeletedFile)))
        {
            // Another app finished the deletion and the song was added again in the same moment.
            LibraryIo.Retry(() => Directory.Move(trash, Dir(id)));
            return true;
        }
        LibraryIo.DeleteTree(trash);
        return true;
    }

    private void DeleteLater(string id, TimeSpan wait)
    {
        if (_disposed) return;
        _doomed[id] = DateTime.UtcNow + wait;
        _deletions ??= new Timer(_ => FinishDeletions());
        ScheduleDeletions();
    }

    private void ScheduleDeletions()
    {
        if (_doomed.Count == 0) return;
        var wait = _doomed.Values.Min() - DateTime.UtcNow;
        _deletions?.Change(wait > TimeSpan.Zero ? wait : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }

    private void FinishDeletions()
    {
        lock (_gate)
        {
            if (_disposed) return;
            try
            {
                bool allowed = CanWrite();
                foreach (var (id, due) in _doomed.ToList())
                {
                    if (due > DateTime.UtcNow) continue;
                    if (allowed && FinishDeletion(id)) _doomed.Remove(id);
                    else _doomed[id] = DateTime.UtcNow + Options.DeleteRetry;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning(e, "could not finish deleting a song"); // it is still marked; the next start tries again
                _doomed.Clear();
            }
            ScheduleDeletions();
        }
    }

    /// <summary>At the start: finishes what an interrupted deletion, adding or writing left behind.</summary>
    private void RemoveLeftovers()
    {
        IEnumerable<string> folders;
        try { folders = Directory.GetDirectories(SongsRoot); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        foreach (string folder in folders)
        {
            string name = Path.GetFileName(folder);
            try
            {
                if (name.StartsWith(LibraryFormat.TrashPrefix, StringComparison.Ordinal)) LibraryIo.DeleteTree(folder);
                else if (name.StartsWith(LibraryFormat.NewPrefix, StringComparison.Ordinal))
                {
                    if (AgeOf(Directory.GetLastWriteTimeUtc(folder)) > LeftoverAge) LibraryIo.DeleteTree(folder);
                }
                else if (!IsValidId(name)) continue;
                else if (IsDeleted(name))
                {
                    var left = DeleteGrace - AgeOf(File.GetLastWriteTimeUtc(Path.Combine(folder, LibraryFormat.DeletedFile)));
                    if (left > TimeSpan.Zero) DeleteLater(name, left < DeleteGrace ? left : DeleteGrace);
                    else if (!FinishDeletion(name)) DeleteLater(name, Options.DeleteRetry);
                }
                else RemoveOldTemporaries(folder);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _log.LogDebug(e, "left {Folder} for the next start", name); }
        }
    }

    private void RemoveOldTemporaries(string folder)
    {
        if (!File.Exists(Path.Combine(folder, LibraryFormat.MetaFile)) && !File.Exists(Path.Combine(folder, LibraryFormat.SongFile))) return; // not a song
        string parts = Path.Combine(folder, LibraryFormat.PartsFolder);
        foreach (string place in new[] { folder, parts, Path.Combine(folder, LibraryFormat.MixesFolder) })
        {
            if (!Directory.Exists(place)) continue;
            foreach (string file in Directory.GetFiles(place))
            {
                bool leftover = file.EndsWith(".tmp", StringComparison.Ordinal)
                    || place == parts && file.EndsWith(".wav", StringComparison.Ordinal) && !File.Exists(Path.ChangeExtension(file, ".json"));
                if (leftover && AgeOf(File.GetLastWriteTimeUtc(file)) > LeftoverAge) LibraryIo.TryDeleteFile(file);
            }
        }
    }

    private TimeSpan AgeOf(DateTime modifiedUtc) => _clock.UtcNow - new DateTimeOffset(modifiedUtc, TimeSpan.Zero);

    // ------------------------------------------------------------------------------------- sizes

    /// <summary>Sum of the lengths of all files of the song, added parts and saved versions included.</summary>
    public long TrackBytes(string id)
    {
        var everything = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        long total = 0;
        try
        {
            foreach (var file in new DirectoryInfo(Dir(id)).EnumerateFiles("*", everything))
            {
                try { total += file.Length; }
                catch (IOException) { }
            }
        }
        catch (IOException) { }
        return total;
    }

    /// <summary>Total size of every song in the library, kept ones included.</summary>
    public long TotalBytes()
    {
        lock (_gate) return SongSizes(_ => true).Values.Sum();
    }

    /// <summary>What the kept songs use. They do not count towards <see cref="StemLibraryOptions.MaxBytes"/>.</summary>
    public long KeptBytes()
    {
        lock (_gate) return SongSizes(IsKept).Values.Sum();
    }

    private Dictionary<string, long> SongSizes(Func<string, bool> which) =>
        SongFolders().Where(id => (TryMeta(id) is not null || IsAdded(id)) && which(id)).ToDictionary(id => id, TrackBytes, StringComparer.Ordinal);

    private bool IsKept(string id) => SongReader.IsKept(Dir(id), TryMeta(id));

    // ---------------------------------------------------------------------------------- cleaning up

    /// <summary>
    /// Deletes least recently used songs until those that are not kept fit <see cref="StemLibraryOptions.MaxBytes"/>.
    /// Never a song in <paramref name="protect"/> (the one playing, anything still being separated), a kept or pinned one,
    /// one with added parts or saved versions, one with a live writer lock (held by any process, this one included), one
    /// in a newer format, or one used within <see cref="StemLibraryOptions.RecentUse"/>, even if that leaves the library
    /// over its cap. Returns the ids removed, oldest first.
    /// </summary>
    public IReadOnlyList<string> Evict(IReadOnlyCollection<string>? protect = null)
    {
        var protectedIds = new HashSet<string>(protect ?? Array.Empty<string>(), StringComparer.Ordinal);
        var removed = new List<string>();
        lock (_gate)
        {
            Rescan();
            if (!CanWrite()) return removed;
            var sizes = SongSizes(id => !IsKept(id));
            long total = sizes.Values.Sum();
            foreach (string id in sizes.Keys.OrderBy(id => UsedTime(id, TryMeta(id))).ToList())
            {
                if (total <= Options.MaxBytes) break;
                if (protectedIds.Contains(id) || !IsEvictable(id) || !CleanUp(id)) continue;
                total -= sizes[id];
                removed.Add(id);
            }
        }
        return removed;
    }

    /// <summary>Everything that keeps a song from being cleaned up, asked at the moment it would go.</summary>
    private bool IsEvictable(string id)
    {
        var meta = TryMeta(id);
        if (meta is null && !IsAdded(id)) return false;
        if (IsPersonal(Dir(id), meta)) return false;
        if ((meta?.Format ?? SongReader.MetaFormat(Dir(id))) > LibraryFormat.FormatVersion) return false;
        if (GetLockState(id) is LockState.Mine or LockState.Other) return false;
        return UnixNow() - UsedTime(id, meta) >= Options.RecentUse.TotalSeconds;
    }

    /// <summary>Kept, or holding a person's own work.</summary>
    private static bool IsPersonal(string folder, TrackMeta? meta) =>
        SongReader.IsKept(folder, meta) || HasAnything(Path.Combine(folder, LibraryFormat.PartsFolder)) || HasAnything(Path.Combine(folder, LibraryFormat.MixesFolder));

    /// <summary>True for a folder that is not empty, and for one that cannot be looked into.</summary>
    private static bool HasAnything(string folder)
    {
        try { return Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>
    /// Renames the folder, looks once more whether somebody began to keep the song in that moment, then removes it. False
    /// when it stays, whole and under its name.
    /// </summary>
    private bool CleanUp(string id)
    {
        string? trash;
        try { trash = LibraryIo.MoveToTrash(SongsRoot, Dir(id), id); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        if (trash is null) return true;
        BeforeLastLook?.Invoke(trash);
        string lockFile = Path.Combine(trash, LibraryFormat.LockFile);
        if (IsPersonal(trash, null) || File.Exists(lockFile) && LockAge(lockFile) <= Options.LockStale)
        {
            LibraryIo.Retry(() => Directory.Move(trash, Dir(id)));
            return false;
        }
        Forget(id);
        LibraryIo.DeleteTree(trash);
        return true;
    }
}
