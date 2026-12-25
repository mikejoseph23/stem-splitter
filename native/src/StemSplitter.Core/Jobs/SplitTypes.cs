namespace StemSplitter.Core.Jobs;

/// <summary>Where splitting a song stands.</summary>
public enum SplitState
{
    /// <summary>Not split, and nobody asked for it.</summary>
    None,

    /// <summary>Asked for; other songs go first.</summary>
    Queued,

    /// <summary>Being split now, by this program or by another one on the same library.</summary>
    Splitting,

    /// <summary>Every chunk is ready.</summary>
    Done,

    /// <summary>Some chunks are ready and nobody is asking for the rest. Asking again goes on from there.</summary>
    Stopped,

    /// <summary>It failed; <see cref="SplitStatus.Failure"/> says why. Asking again starts another attempt.</summary>
    Failed,
}

/// <summary>What kind of thing went wrong, for a caller that shows its own words.</summary>
public enum SplitFailureKind
{
    /// <summary>The original cannot be decoded.</summary>
    CannotReadAudio,

    /// <summary>Not enough free space.</summary>
    DiskFull,

    /// <summary>No model is installed, or it cannot be loaded.</summary>
    ModelUnavailable,

    /// <summary>The library or the song may not be changed by this version.</summary>
    Library,

    /// <summary>Anything else.</summary>
    Other,
}

/// <summary>Why a split failed.</summary>
/// <param name="Kind">What kind of thing went wrong.</param>
/// <param name="Message">A sentence for a person.</param>
/// <param name="Problem">For <see cref="SplitFailureKind.Library"/>: which rule of the library stopped it, if it was one.</param>
public sealed record SplitFailure(SplitFailureKind Kind, string Message, Library.LibraryProblem? Problem = null);

/// <summary>Splitting one song, at one moment.</summary>
/// <param name="SongId">The song.</param>
/// <param name="State">Where it stands.</param>
/// <param name="Ready">Chunks ready so far.</param>
/// <param name="Total">Chunks in all, or null while the original has not been decoded yet.</param>
/// <param name="Position">For a queued song: how many songs go before it.</param>
/// <param name="Askers">Who asked for it here: names given to <see cref="ISplitRequests.RequestSplit"/>, and <see cref="JobManager.UserAsker"/>.</param>
/// <param name="Failure">Why it failed.</param>
public sealed record SplitStatus(
    string SongId, SplitState State, int Ready = 0, int? Total = null, int? Position = null,
    IReadOnlyList<string>? Askers = null, SplitFailure? Failure = null);

/// <summary>
/// Splitting songs that are already in the library, for a caller that is not the person at this window (the local API).
/// Such a request never becomes the open song and waits behind the songs the person opened. Several callers may ask for
/// the same song; it is split once, and goes on as long as one of them still wants it.
/// </summary>
public interface ISplitRequests
{
    /// <summary>
    /// Asks for a song to be split, or for the rest of it. Returns at once: the original is decoded on the worker. A song
    /// that is already split answers <see cref="SplitState.Done"/> and is not remembered as asked for.
    /// </summary>
    /// <exception cref="Library.TrackNotFoundException">No such song, or it was deleted.</exception>
    /// <exception cref="Library.SongLibraryException">No original, a newer format, or a library this version may not change.</exception>
    SplitStatus RequestSplit(string songId, string asker);

    /// <summary>
    /// Takes back one caller's request. When nobody else wants the song it stops, and the finished chunks stay. False when
    /// this caller had not asked.
    /// </summary>
    bool CancelSplit(string songId, string asker);

    /// <summary>Where the song stands, or null when it is not in the library.</summary>
    SplitStatus? StatusOf(string songId);

    /// <summary>The songs waiting or being split, in working order; only one caller's when <paramref name="asker"/> is given.</summary>
    IReadOnlyList<SplitStatus> SplitQueue(string? asker = null);

    /// <summary>
    /// Is told of every change, with the status at the moment of telling, on the event thread. A song that was deleted
    /// comes as <see cref="SplitState.None"/>. Dispose to stop.
    /// </summary>
    IDisposable SubscribeSplits(Action<SplitStatus> handler);
}
