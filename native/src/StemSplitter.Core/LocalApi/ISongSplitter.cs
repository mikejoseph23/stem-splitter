namespace StemSplitter.Core.LocalApi;

/// <summary>A song's state in the API's words (<c>docs/local-api.md</c>, "Song states"), not the library's.</summary>
public enum SongState
{
    /// <summary>Waiting for its turn.</summary>
    Queued,

    /// <summary>Being read or split, here or by another program.</summary>
    Splitting,

    /// <summary>Every chunk is ready.</summary>
    Done,

    /// <summary>Not finished, and nobody is working on it.</summary>
    Stopped,

    /// <summary>It went wrong.</summary>
    Failed,
}

/// <summary>Where a song stands.</summary>
/// <param name="Song">The song id.</param>
/// <param name="State">The state.</param>
/// <param name="Ready">Chunks that are on disk and marked ready.</param>
/// <param name="Total">All chunks; 0 until the file has been decoded.</param>
/// <param name="Position">For <see cref="SongState.Queued"/>: 1 is the next one, songs the user opened included.</param>
/// <param name="Problem">For <see cref="SongState.Failed"/>: why.</param>
public sealed record SongProgress(string Song, SongState State, int Ready, int Total, int? Position = null, ApiReason? Problem = null);

/// <summary>
/// What the local API needs from the library and the job queue, and nothing more. <c>asker</c> is
/// <see cref="ApiCaller.Key"/>: requests belong to an app, not to a connection, so closing the app leaves them running.
/// </summary>
/// <remarks>
/// Song ids arrive already checked against the pattern (<see cref="SongIds.IsValid"/>); whether the song exists is for the
/// implementation to say. Calls refuse with <see cref="ApiRefusedException"/>; any other exception reaches the client as
/// <c>internal</c>, without its text. Everything may be called from any thread and must answer within 5 seconds, so
/// decoding and model loading happen after <see cref="RequestAsync"/> has answered.
/// </remarks>
public interface ISongSplitter
{
    /// <summary>
    /// Null when a request made now would be accepted; otherwise why not: <see cref="ApiReason.Starting"/>,
    /// <see cref="ApiReason.ModelMissing"/>, <see cref="ApiReason.LiveBusy"/>, <see cref="ApiReason.LibraryUnavailable"/> or
    /// <see cref="ApiReason.LibraryTooNew"/>.
    /// </summary>
    ApiReason? NotReady { get; }

    /// <summary>The songs <paramref name="asker"/> asked for that are queued or splitting, in the order they will be done.</summary>
    IReadOnlyList<SongProgress> QueueOf(string asker);

    /// <summary>
    /// Asks for a song to be split and answers at once with its state. Safe to repeat: a finished song is
    /// <see cref="SongState.Done"/>, one being split its count, a stopped or failed one starts again and keeps its chunks.
    /// </summary>
    Task<SongProgress> RequestAsync(string asker, string song, CancellationToken ct);

    /// <summary>
    /// Takes back <paramref name="asker"/>'s request and answers with the state the song is in then. A song somebody else
    /// also wants goes on. A song this asker never asked for changes nothing.
    /// </summary>
    Task<SongProgress> CancelAsync(string asker, string song, CancellationToken ct);

    /// <summary>
    /// Raised with the asker for each song it asked for, at every change of state and at every finished chunk, until the
    /// song is done, stopped or failed. A chunk is on disk and marked ready before the event that counts it. The API
    /// thins the messages out; the implementation need not.
    /// </summary>
    event Action<string, SongProgress>? Progress;
}

/// <summary>Stands in until the shared library is connected: every request is refused, because there is no shared library yet.</summary>
public sealed class NoSongSplitter : ISongSplitter
{
    /// <inheritdoc />
    public ApiReason? NotReady => ApiReason.LibraryUnavailable;

    /// <inheritdoc />
    public IReadOnlyList<SongProgress> QueueOf(string asker) => [];

    /// <inheritdoc />
    public Task<SongProgress> RequestAsync(string asker, string song, CancellationToken ct) =>
        Task.FromException<SongProgress>(new ApiRefusedException(ApiReason.LibraryUnavailable));

    /// <inheritdoc />
    public Task<SongProgress> CancelAsync(string asker, string song, CancellationToken ct) =>
        Task.FromException<SongProgress>(new ApiRefusedException(ApiReason.SongNotFound));

    /// <inheritdoc />
    public event Action<string, SongProgress>? Progress { add { } remove { } }
}
