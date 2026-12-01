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
