using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Live;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Library;

/// <summary>What one look at the older library did.</summary>
/// <param name="Moved">Ids of the songs that are now in the shared library and no longer in the older one.</param>
/// <param name="Waiting">Names of folders that can't be moved just now: in use, locked, or refused. They are tried again.</param>
public sealed record MoveResult(IReadOnlyList<string> Moved, IReadOnlyList<string> Waiting);

/// <summary>How far the move of the older songs is.</summary>
/// <param name="Total">Songs this look at the older library found.</param>
/// <param name="Done">How many of them were moved.</param>
/// <param name="Moving">The look is still going on.</param>
/// <param name="Waiting">After the look: songs in use elsewhere, tried again every minute.</param>
public sealed record MoveProgress(int Total, int Done, bool Moving, int Waiting)
{
    /// <summary>Nothing to move.</summary>
    public static MoveProgress None { get; } = new(0, 0, false, 0);
}

/// <summary>
/// Moves the songs of versions up to 2.1.1 into the shared library, in the background, by the rules of
/// <c>docs/library-format.md</c>, "Moving older libraries". The original always goes last, so a move that stops anywhere
/// is taken up by the next start and loses nothing.
/// </summary>
/// <remarks>
/// It opens both folders for itself. To this program's own library and jobs it is therefore just another process, and the
/// locks that keep programs apart keep it apart from them too. Two movers at once are safe for the same reason: each
/// song's <c>writer.lock</c> in the older folder decides.
/// </remarks>
public sealed class LibraryMover : IDisposable
{
    /// <summary>How long songs that could not be moved wait before the next try.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(1);

    /// <summary>A song marked as used this recently may be open in some app: it is marked once a minute while it is.</summary>
    private static readonly TimeSpan InUse = TimeSpan.FromMinutes(2);

    private const int BlockBytes = 1 << 20;

    private readonly LibraryPlace _place;
    private readonly ILibraryFiles _files;
    private readonly IClock _clock;
    private readonly ILogger _log;
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _firstLook = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _work = Task.CompletedTask;
    private int _started;

    /// <summary>Builds the mover for a place. Nothing happens until <see cref="Start"/>.</summary>
    public LibraryMover(LibraryPlace place, ILibraryFiles? files = null, IClock? clock = null, ILogger<LibraryMover>? logger = null)
    {
        _place = place;
        _files = files ?? new PortableLibraryFiles();
        _clock = clock ?? new SystemClock();
        _log = logger ?? NullLogger<LibraryMover>.Instance;
    }

    /// <summary>Tests: called with the name of each step just after it was done.</summary>
    internal Action<string>? AfterStep { get; init; }

    /// <summary>Tests: waits between two looks.</summary>
    internal Func<TimeSpan, CancellationToken, Task> Wait { get; init; } = Task.Delay;

    /// <summary>Completes when the older library was looked through once (or there is nothing to do). Never fails.</summary>
    public Task FirstLook => _firstLook.Task;

    /// <summary>Completes when nothing is left to move, or after <see cref="Stop"/>. Never fails.</summary>
    public Task Finished => _work;

    /// <summary>How far the move is. All zero while there is nothing to move.</summary>
    public MoveProgress Progress { get; private set; } = MoveProgress.None;

    /// <summary><see cref="Progress"/> changed. Raised on the mover's own thread.</summary>
    public event Action? Changed;

    private void Tell(MoveProgress progress)
    {
        if (progress == Progress) return;
        Progress = progress;
        Changed?.Invoke();
    }

    /// <summary>Starts moving in the background, if this run is to move anything.</summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) return;
        if (_place.MoveFrom is null) _firstLook.TrySetResult();
        else _work = Task.Run(RunAsync);
    }

    /// <summary>Stops after the current step and waits for it. The next start goes on with the rest.</summary>
    public void Stop()
    {
        _stop.Cancel();
        _work.GetAwaiter().GetResult();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Stop();
        _stop.Dispose();
    }

    private async Task RunAsync()
    {
        try
        {
            while (true)
            {
                bool again;
                try { again = RunOnce(_stop.Token).Waiting.Count > 0; }
                catch (Exception e) when (IsTrouble(e))
                {
                    _log.LogWarning(e, "the older song library could not be looked through");
                    Tell(Progress with { Moving = false });
                    again = true;
                }
                _firstLook.TrySetResult();
                if (!again) return;
                await Wait(RetryAfter, _stop.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { } // the app closes; the next start goes on
        catch (Exception e) { _log.LogError(e, "moving the older song library stopped"); }
        finally { _firstLook.TrySetResult(); }
    }

    /// <summary>Looks through the older library once and moves what can be moved.</summary>
    public MoveResult RunOnce(CancellationToken ct = default)
    {
        var moved = new List<string>();
        var waiting = new List<string>();
        if (_place.MoveFrom is not { } older) return new MoveResult(moved, waiting);
        if (!LibraryPlace.IsSharingOn(_place.Root)) // the person removed the shared folder: it is not made again behind their back
        {
            Tell(MoveProgress.None);
            return new MoveResult(moved, waiting);
        }

        using var to = new StemLibrary(_place.Root, new StemLibraryOptions { Layout = LibraryLayout.Shared }, _clock, files: _files);
        if (to.Access != LibraryAccess.ReadWrite) return new MoveResult(moved, waiting); // a newer app's library, or a damaged one
        string copies = Path.Combine(to.Root, LibraryFormat.MovingFolder);
        RemoveOldCopies(copies, older);
        if (!Directory.Exists(older)) return new MoveResult(moved, waiting);

        // Opening it also finishes interrupted deletions there.
        using var from = new StemLibrary(older, new StemLibraryOptions(), _clock, files: _files);
        var live = new LiveSessionRecovery(from).Run();
        if (live.Skipped is { } busy) waiting.AddRange(busy);

        var ids = from.List().Where(t => SongIds.IsSong(t.Id) && t.Format <= LibraryFormat.FormatVersion).Select(t => t.Id).ToList(); // the most recently used first
        ids.RemoveAll(id => HasTheOnlyOriginal(from, to, id));
        // Trying a song in use again is not worth a new line on the screen every minute.
        if (ids.Count == 0 || Progress.Waiting == 0) Tell(new MoveProgress(ids.Count, 0, ids.Count > 0, 0));
        if (ids.Count == 0) return new MoveResult(moved, waiting);
        Directory.CreateDirectory(to.SongsRoot);
        bool sameDrive = _files.SameDrive(from.SongsRoot, to.SongsRoot);
        foreach (string id in ids)
        {
            ct.ThrowIfCancellationRequested();
            bool done = false;
            try
            {
                done = Directory.Exists(to.SongFolder(id)) ? Merge(from, to, id, ct)
                    : sameDrive ? Rename(from, to, id)
                    : Copy(from, to, id, Path.Combine(copies, id), ct);
            }
            catch (Exception e) when (IsTrouble(e)) { _log.LogInformation(e, "{Song} stays in the older library for now", id); }
            (done ? moved : waiting).Add(id);
            if (Progress.Moving) Tell(Progress with { Done = moved.Count });
        }
        Tell(new MoveProgress(ids.Count, moved.Count, false, ids.Count - moved.Count));
        RemoveOldCopies(copies, older); // and the folder itself, now that it is empty
        _log.LogInformation("older song library: {Moved} songs moved, {Waiting} to try again", moved.Count, waiting.Count);
        return new MoveResult(moved, waiting);
    }

    /// <summary>What can go wrong with one song without stopping the others.</summary>
    private static bool IsTrouble(Exception e) => e is IOException or UnauthorizedAccessException or InvalidOperationException or KeyNotFoundException;

    private void Done(string step) => AfterStep?.Invoke(step);

    // --------------------------------------------------------------------------------- one song

    /// <summary>The same drive: one rename, done or not done. The lock goes along.</summary>
    private bool Rename(StemLibrary from, StemLibrary to, string id)
    {
        if (!from.AcquireWriter(id)) return false;
        try
        {
            Done("locked");
            string source = from.SongFolder(id), target = to.SongFolder(id);
            string token = from.PassLockOn(id);
            try { LibraryIo.Retry(() => Directory.Move(source, target), giveUp: () => Directory.Exists(target)); }
            catch
            {
                from.TakeLock(id, token);
                throw;
            }
            to.TakeLock(id, token);
            Done("renamed");
            return true;
        }
        finally
        {
            from.ReleaseWriter(id);
            to.ReleaseWriter(id);
        }
    }

    /// <summary>Another drive: a checked copy gets the song's name in one step, and only then does the original go.</summary>
    private bool Copy(StemLibrary from, StemLibrary to, string id, string copy, CancellationToken ct)
    {
        if (!from.AcquireWriter(id)) return false;
        try
        {
            Done("locked");
            LibraryIo.DeleteTree(copy); // left from before
            if (Directory.Exists(copy) || _files.FreeBytes(to.Root) is { } free && free < from.TrackBytes(id)) return false;
            string source = from.SongFolder(id), target = to.SongFolder(id);
            foreach (string name in FilesOf(source))
            {
                CopyFile(Path.Combine(source, name), Path.Combine(copy, name), ct);
                File.SetLastWriteTimeUtc(Path.Combine(copy, name), File.GetLastWriteTimeUtc(Path.Combine(source, name))); // in .moving/ nobody looks at it
                Done("copied " + name);
            }
            if (!from.RefreshWriter(id)) return false; // the computer slept, and somebody else has the song now
            LibraryIo.Retry(() => Directory.Move(copy, target), giveUp: () => Directory.Exists(target));
            Done("renamed");
            return RemoveOriginal(from, id);
        }
        finally
        {
            LibraryIo.DeleteTree(copy); // gone already when all went well
            from.ReleaseWriter(id);
        }
    }

    /// <summary>
    /// The song is in both places: the copy with more ready chunks gives the split. Everything else in the shared library
    /// stays, and what only the older copy has is added to it.
    /// </summary>
    private bool Merge(StemLibrary from, StemLibrary to, string id, CancellationToken ct)
    {
        string source = from.SongFolder(id), target = to.SongFolder(id);
        if (!to.IsPresent(id)) return false; // being deleted: wait until it is gone
        if (!from.AcquireWriter(id)) return false;
        try
        {
            if (OlderIsBetter(from, to, id))
            {
                // Only a split can be playing from the files that change. An added song keeps its original, so it may be open.
                if (SongReader.HasUsableMeta(target) && _clock.UtcNow - LastUse(target) < InUse || !to.TryLockFolder(id)) return false;
                if (OlderIsBetter(from, to, id) && !TakeOlderSplit(from, to, id, ct)) return false;
            }
            var original = MissingOriginal(source, target);
            foreach (string name in FilesOf(source))
            {
                bool personal = !SplitFiles.Contains(name) && !name.StartsWith("source.", StringComparison.Ordinal);
                if ((personal || name == original) && !File.Exists(Path.Combine(target, name))) CopyInto(Path.Combine(source, name), Path.Combine(target, name), ct);
            }
            if (from.Info(id).Pinned && to.FindSong(id) is not { Kept: true }) to.SetKeep(id, true);
            Done("merged");
            return RemoveOriginal(from, id);
        }
        finally
        {
            to.ReleaseWriter(id);
            from.ReleaseWriter(id);
        }
    }

    /// <summary>
    /// The song is in the shared library with a split in a newer format and without its original, which this version may
    /// not add there. The older copy stays, because it holds the only one.
    /// </summary>
    private static bool HasTheOnlyOriginal(StemLibrary from, StemLibrary to, string id) =>
        SongReader.MetaFormat(to.SongFolder(id)) > LibraryFormat.FormatVersion && MissingOriginal(from.SongFolder(id), to.SongFolder(id)) is not null;

    /// <summary>What belongs to the split itself. Only the copy that wins gives these.</summary>
    private static readonly string[] SplitFiles = [LibraryFormat.MetaFile, LibraryFormat.StemsFile, LibraryFormat.PeaksFile, LibraryFormat.DecoderFile];

    private static bool OlderIsBetter(StemLibrary from, StemLibrary to, string id)
    {
        int older = from.Info(id).ChunksReady.Count(r => r);
        if (to.TryInfo(id) is { } there) return there.Format <= LibraryFormat.FormatVersion && older > there.ChunksReady.Count(r => r);
        if (SongReader.MetaFormat(to.SongFolder(id)) > LibraryFormat.FormatVersion) return false;
        return older > 0 || to.FindSong(id) is not { State: not SongState.Damaged };
    }

    /// <summary>
    /// Puts the older copy's split in the place of the one in the shared library. Holding both locks. <c>meta.json</c> goes
    /// first and comes back last, so nobody ever reads flags that don't fit the samples.
    /// </summary>
    private bool TakeOlderSplit(StemLibrary from, StemLibrary to, string id, CancellationToken ct)
    {
        string source = from.SongFolder(id), target = to.SongFolder(id), meta = Path.Combine(target, LibraryFormat.MetaFile);
        var ready = new List<(string Temp, string Name)>();
        try
        {
            foreach (string name in SplitFiles.Append(MissingOriginal(source, target)).OfType<string>().Where(n => File.Exists(Path.Combine(source, n))))
            {
                string temp = LibraryIo.TempFor(Path.Combine(target, name));
                ready.Add((temp, name));
                CopyFile(Path.Combine(source, name), temp, ct);
            }
            Done("both copied");
            if (!from.RefreshWriter(id) || !to.RefreshWriter(id)) return false;
            LibraryIo.Retry(() => File.Delete(meta));
            Done("meta removed");
            foreach (string name in SplitFiles.Where(n => ready.All(r => r.Name != n))) LibraryIo.Retry(() => File.Delete(Path.Combine(target, name)));
            foreach (var (temp, name) in ready.OrderBy(r => r.Name == LibraryFormat.MetaFile))
            {
                LibraryIo.Retry(() => _files.Replace(temp, Path.Combine(target, name)));
                Done("replaced " + name);
            }
            return true;
        }
        finally
        {
            foreach (var (temp, _) in ready) LibraryIo.TryDeleteFile(temp);
        }
    }

    /// <summary>Name of the older copy's original when the shared library has none, else null.</summary>
    private static string? MissingOriginal(string source, string target) =>
        OriginalIn(target) is null ? OriginalIn(source) : null;

    private static string? OriginalIn(string folder)
    {
        JsonFile.Read(Path.Combine(folder, LibraryFormat.SongFile), out var song);
        TrackMeta? meta = null;
        try { meta = TrackMeta.Parse(LibraryIo.ReadAllBytes(Path.Combine(folder, LibraryFormat.MetaFile)), Path.GetFileName(folder)); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
        return SongReader.FindOriginal(folder, song, meta);
    }

    /// <summary>
    /// Renames the original out of the way, then deletes it. False when that is refused: the song is then in both places
    /// until the next try.
    /// </summary>
    private bool RemoveOriginal(StemLibrary from, string id)
    {
        string token = from.PassLockOn(id);
        string? trash;
        try { trash = LibraryIo.MoveToTrash(from.SongsRoot, from.SongFolder(id), id); }
        catch
        {
            from.TakeLock(id, token);
            throw;
        }
        Done("original renamed");
        if (trash is not null) LibraryIo.DeleteTree(trash);
        Done("original deleted");
        return true;
    }

    // ------------------------------------------------------------------------------------- files

    /// <summary>The song's files as paths inside its folder, without locks and unfinished temporary files.</summary>
    private static List<string> FilesOf(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f))
            .Where(n => !n.StartsWith(LibraryFormat.LockFile, StringComparison.Ordinal) && !n.EndsWith(".tmp", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal).ToList();

    private DateTimeOffset LastUse(string folder)
    {
        string used = Path.Combine(folder, LibraryFormat.UsedFile);
        return File.Exists(used) ? new DateTimeOffset(File.GetLastWriteTimeUtc(used), TimeSpan.Zero) : DateTimeOffset.MinValue;
    }

    /// <summary>Copies one file under a temporary name and gives it its own, and its date, when it is whole.</summary>
    private void CopyInto(string source, string target, CancellationToken ct)
    {
        string temp = LibraryIo.TempFor(target);
        try
        {
            CopyFile(source, temp, ct);
            LibraryIo.Retry(() => _files.Replace(temp, target));
            File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(source));
        }
        finally { LibraryIo.TryDeleteFile(temp); }
    }

    /// <summary>
    /// Copies a file, flushes it to disk and checks its size. Stops between two blocks. The copy looks new: with the
    /// original's date, another program could take a temporary file for a leftover and delete it.
    /// </summary>
    private void CopyFile(string source, string target, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1))
        using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1))
        {
            var block = new byte[BlockBytes];
            for (int n; (n = input.Read(block)) > 0; output.Write(block, 0, n)) ct.ThrowIfCancellationRequested();
            output.Flush(flushToDisk: true);
            if (output.Length != input.Length) throw new IOException($"the copy of {source} has the wrong size");
        }
        if (new FileInfo(target).Length != new FileInfo(source).Length) throw new IOException($"the copy of {source} has the wrong size");
    }

    /// <summary>Copies that were never finished and whose original is gone, once they are over a day old.</summary>
    private void RemoveOldCopies(string copies, string older)
    {
        try
        {
            if (!Directory.Exists(copies)) return;
            foreach (string copy in Directory.GetDirectories(copies))
                if (!Directory.Exists(Path.Combine(older, Path.GetFileName(copy)))
                    && _clock.UtcNow - new DateTimeOffset(Directory.GetLastWriteTimeUtc(copy), TimeSpan.Zero) > TimeSpan.FromDays(1))
                    LibraryIo.DeleteTree(copy);
            if (!Directory.EnumerateFileSystemEntries(copies).Any()) Directory.Delete(copies);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _log.LogDebug(e, "left unfinished copies for the next start"); }
    }
}
