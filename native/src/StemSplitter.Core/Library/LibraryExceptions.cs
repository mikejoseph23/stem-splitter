using StemSplitter.Core.Localization;

namespace StemSplitter.Core.Library;

/// <summary>The track id is not in the library.</summary>
public sealed class TrackNotFoundException : KeyNotFoundException
{
    /// <summary>Builds the exception for a track id.</summary>
    public TrackNotFoundException(string trackId) : base($"track not found: {trackId}") => TrackId = trackId;

    /// <summary>The id that was asked for.</summary>
    public string TrackId { get; }
}

/// <summary>The requested chunk has not been separated yet.</summary>
public sealed class ChunkNotReadyException : InvalidOperationException
{
    /// <summary>Builds the exception for a chunk.</summary>
    public ChunkNotReadyException(string trackId, int index) : base($"{trackId} chunk {index} is not separated yet") { }
}

/// <summary>The operation needs every chunk separated first.</summary>
public sealed class TrackIncompleteException : InvalidOperationException
{
    /// <summary>Builds the exception for a track.</summary>
    public TrackIncompleteException(string trackId) : base($"{trackId} is not fully separated yet") { }
}

/// <summary>Another process holds this track's writer lock.</summary>
public sealed class WriterLockHeldException : InvalidOperationException
{
    /// <summary>Builds the exception for a track.</summary>
    public WriterLockHeldException(string trackId) : base($"another process is separating {trackId}") { }
}

/// <summary>This process held the track's writer lock but no longer does (a stale takeover happened).</summary>
public sealed class WriterLockLostException : InvalidOperationException
{
    /// <summary>Builds the exception for a track.</summary>
    public WriterLockLostException(string trackId) : base($"the writer lock for {trackId} was taken over") { }
}

/// <summary>Why the library, or one song in it, cannot be used as asked.</summary>
public enum LibraryProblem
{
    /// <summary>A newer app raised <c>min_writer</c>: this version may only read the library.</summary>
    ReadOnly,

    /// <summary>A newer app raised <c>min_reader</c>: this version cannot open the library.</summary>
    TooNew,

    /// <summary><c>library.json</c> is damaged or cannot be opened.</summary>
    Unreadable,

    /// <summary>The song's <c>meta.json</c> has a newer format: it can be played, not changed.</summary>
    NewerSong,

    /// <summary>Chunks were made with a decoder this version does not know, so it cannot make the rest fit.</summary>
    UnknownDecoder,

    /// <summary>Not enough free space.</summary>
    DiskFull,

    /// <summary>The song is being deleted and its folder is still there.</summary>
    BeingDeleted,

    /// <summary>The song has no original file to split.</summary>
    NoOriginal,

    /// <summary>The song's id names another model than the one in use.</summary>
    OtherModel,
}

/// <summary>The library refuses, for a reason a person can act on. The message is a whole sentence for them.</summary>
public sealed class SongLibraryException : InvalidOperationException
{
    /// <summary>Builds the exception for a reason; the sentence follows from it.</summary>
    public SongLibraryException(LibraryProblem problem, params object[] args)
        : base(args.Length == 0 ? CoreText.Get("Library." + problem) : CoreText.Format("Library." + problem, args)) => Problem = problem;

    /// <summary>The reason.</summary>
    public LibraryProblem Problem { get; }
}
