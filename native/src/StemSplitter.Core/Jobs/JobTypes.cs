using StemSplitter.Core.Audio;
using StemSplitter.Core.Library;

namespace StemSplitter.Core.Jobs;

/// <summary>What happened to a track. The names match the web version's events (<c>chunk_ready</c>, <c>done</c>, <c>error</c>).</summary>
public enum JobEventType
{
    /// <summary>A chunk's samples are final and flagged ready (separated here, or by another process this one follows).</summary>
    ChunkReady,

    /// <summary>Every chunk of the track is ready.</summary>
    Done,

    /// <summary>The track failed; the message says why. Other tracks carry on.</summary>
    Error,
}

/// <summary>An event for one track.</summary>
/// <param name="Type">What happened.</param>
/// <param name="TrackId">Which track.</param>
/// <param name="Index">The chunk index, for <see cref="JobEventType.ChunkReady"/>.</param>
/// <param name="Message">A readable reason, for <see cref="JobEventType.Error"/>.</param>
public sealed record JobEvent(JobEventType Type, string TrackId, int? Index = null, string? Message = null);

/// <summary>Where a track stands in the job manager.</summary>
public enum JobState
{
    /// <summary>Being worked on (or followed) as the current track.</summary>
    Active,

    /// <summary>Paused behind the active track.</summary>
    Queued,

    /// <summary>Complete.</summary>
    Done,

    /// <summary>Failed.</summary>
    Error,

    /// <summary>In the library, incomplete, with no job.</summary>
    Idle,

    /// <summary>Not in the library.</summary>
    Unknown,
}

/// <summary>A track's state and, for <see cref="JobState.Error"/>, why.</summary>
public sealed record JobStatus(JobState State, string? Error = null);

/// <summary>Tunables for <see cref="JobManager"/>.</summary>
public sealed record JobManagerOptions
{
    /// <summary>Samples per chunk for tracks this manager creates (10 seconds).</summary>
    public int ChunkSamples { get; init; } = StemLibraryOptions.DefaultChunkSamples;

    /// <summary>
    /// The model id used in a track's id when the separator cannot be created (no model installed), so a track that was
    /// separated earlier is still found. Null means a submit with no model fails at once.
    /// </summary>
    public string? FallbackModelId { get; init; }

    /// <summary>
    /// The title for a file that is submitted without one: its tags (<c>Artist - Title</c>), else its file name. Null means
    /// the file name without its extension. The composition root sets it to the ffprobe label, the same rule the web version
    /// uses, so a track is named the same whichever version opened it first.
    /// </summary>
    public Func<string, string>? TitleOf { get; init; }

    /// <summary>The tags of a file, for the separate title and artist in a format 3 library's <c>song.json</c>.</summary>
    public Func<string, TrackTags>? TagsOf { get; init; }

    /// <summary>How often a followed track's <c>meta.json</c> is re-read (about twice a second).</summary>
    public TimeSpan FollowPoll { get; init; } = TimeSpan.FromMilliseconds(500);
}

/// <summary>The surface the player, the commands and the view models use to get tracks separated.</summary>
public interface IJobManager
{
    /// <summary>Registers a file, queues it and makes it the active track. A complete track returns at once with no job.</summary>
    TrackInfo Submit(string sourcePath, string? title = null, string? trackId = null);

    /// <summary>Makes a library track active again, restarting its separation from the stored source.</summary>
    TrackInfo Resume(string trackId);

    /// <summary>Separates from <paramref name="chunk"/> onward next (takes effect after the chunk in flight) and makes the track active.</summary>
    void SetPriority(string trackId, int chunk);

    /// <summary>Receives events for one track, or for every track when <paramref name="trackId"/> is null. Dispose to unsubscribe.</summary>
    IDisposable Subscribe(string? trackId, Action<JobEvent> handler);

    /// <summary>The track's state, for a late subscriber's first message.</summary>
    JobStatus Status(string trackId);

    /// <summary>The track the worker is on (or would be on): the most recently activated unfinished one.</summary>
    string? ActiveTrack { get; }

    /// <summary>Drops any job for the track and removes it from the library.</summary>
    void DeleteTrack(string trackId);

    /// <summary>
    /// Stops the worker from starting another chunk, and returns once the chunk in flight has been committed, so the
    /// model is free for something that cannot wait (a live session's windows). Queued tracks keep their place and
    /// carry on when the returned lease is disposed. Leases count: separation resumes when the last one is disposed.
    /// </summary>
    /// <param name="timeout">How long to wait for the chunk in flight (default 30 seconds).</param>
    /// <exception cref="TimeoutException">The chunk in flight did not finish in time; separation is not paused.</exception>
    IDisposable Pause(TimeSpan? timeout = null);

    /// <summary>True while a <see cref="Pause"/> lease is open.</summary>
    bool IsPaused { get; }
}
