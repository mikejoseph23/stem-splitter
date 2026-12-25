namespace StemSplitter.Core.Library;

public sealed partial class StemLibrary
{
    // What LibraryMover needs beyond the public surface: passing a held writer.lock on when its folder is renamed into
    // another library, and locking a folder whatever state its song is in.

    /// <summary>
    /// True while the song is in the other of the two folders that can hold songs (<see cref="StemLibraryOptions.OtherSongs"/>),
    /// so it is not gone although it is not listed here.
    /// </summary>
    public bool IsElsewhere(string id) => Options.OtherSongs is { } other && IsValidId(id) && Directory.Exists(Path.Combine(other, id));

    /// <summary>One sentence for the person about the library as a whole, or null when all is well.</summary>
    public string? Notice => AccessProblem ?? Options.PlaceProblem;

    /// <summary>Takes the song's <c>writer.lock</c>, also when the song is damaged. False when somebody holds it or the song is deleted.</summary>
    internal bool TryLockFolder(string id)
    {
        lock (_gate)
        {
            EnsureWritable();
            if (_held.ContainsKey(id) || !TryCreateLock(id)) return false;
            StartHeartbeat();
            if (!IsDeleted(id)) return true;
            ReleaseLocked(id);
            return false;
        }
    }

    /// <summary>Stops looking after a held lock and leaves its file where it is. Returns what <see cref="TakeLock"/> needs.</summary>
    /// <exception cref="WriterLockLostException">Another process took the lock over meanwhile.</exception>
    internal string PassLockOn(string id)
    {
        lock (_gate)
        {
            AssertHeld(id);
            _held.Remove(id, out var token);
            return token!;
        }
    }

    /// <summary>Looks after a lock file that is now in this library's folder of the song.</summary>
    internal void TakeLock(string id, string token)
    {
        lock (_gate)
        {
            _held[id] = token;
            StartHeartbeat();
        }
    }
}
