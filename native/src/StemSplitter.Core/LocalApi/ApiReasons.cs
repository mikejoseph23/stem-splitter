namespace StemSplitter.Core.LocalApi;

/// <summary>Why a call was refused or a split failed: the reasons of <c>docs/local-api.md</c>, "Errors".</summary>
public enum ApiReason
{
    /// <summary>Stem Splitter is working on live audio.</summary>
    LiveBusy,

    /// <summary>The user hasn't allowed this app.</summary>
    NotApproved,

    /// <summary>The app or its model is still loading.</summary>
    Starting,

    /// <summary>Set-up isn't finished.</summary>
    ModelMissing,

    /// <summary>No such song in the library, or it was deleted.</summary>
    SongNotFound,

    /// <summary>The song has no original to split.</summary>
    NoSource,

    /// <summary>The original can't be decoded.</summary>
    CannotReadAudio,

    /// <summary>Not enough space.</summary>
    DiskFull,

    /// <summary>The shared library can't be used.</summary>
    LibraryUnavailable,

    /// <summary>A newer app raised the library's format.</summary>
    LibraryTooNew,

    /// <summary>The client's API number is below the lowest one supported.</summary>
    ApiTooOld,

    /// <summary>Sharing was just turned on, and the app is about to restart.</summary>
    LibraryMoving,

    /// <summary>The user doesn't share the songs, so there is no library to split in.</summary>
    SharingOff,

    /// <summary>Anything else.</summary>
    Internal,
}

/// <summary>One error as it goes on the wire. The words are fixed here, so no path, file name or exception text can get out.</summary>
/// <param name="Code">The JSON-RPC code; always the same one for a reason.</param>
/// <param name="Reason">The fixed word the client goes by.</param>
/// <param name="Message">A plain English sentence for the client's log. Not shown to a user, so not translated.</param>
/// <param name="Retry">True when the same call can work later without the user changing the song or updating an app.</param>
/// <param name="Why">With <see cref="ApiReason.SharingOff"/>: what stands in the way of turning sharing on, in one fixed word.</param>
public sealed record ApiError(int Code, string Reason, string Message, bool Retry, string? Why = null)
{
    /// <summary>The reason of every mistake in a message itself.</summary>
    public const string InvalidRequestReason = "invalid_request";

    /// <summary>Not valid JSON.</summary>
    public static ApiError Parse { get; } = new(-32700, InvalidRequestReason, "The message isn't valid JSON.", false);

    /// <summary>Not a valid request.</summary>
    public static ApiError InvalidRequest { get; } = new(-32600, InvalidRequestReason, "The message isn't a valid request.", false);

    /// <summary>Unknown method.</summary>
    public static ApiError UnknownMethod { get; } = new(-32601, InvalidRequestReason, "There is no such method.", false);

    /// <summary>A parameter is missing or wrong.</summary>
    public static ApiError InvalidParams { get; } = new(-32602, InvalidRequestReason, "A parameter is missing or wrong.", false);

    /// <summary>The error for a reason.</summary>
    public static ApiError Of(ApiReason reason) => reason switch
    {
        ApiReason.LiveBusy => new(-32010, "live_busy", "Stem Splitter is busy with live audio.", true),
        ApiReason.NotApproved => new(-32011, "not_approved", "The user hasn't allowed this app to split songs with Stem Splitter.", false),
        ApiReason.Starting => new(-32012, "starting", "Stem Splitter is still starting.", true),
        ApiReason.ModelMissing => new(-32013, "model_missing", "Stem Splitter needs to finish setting up.", true),
        ApiReason.SongNotFound => new(-32014, "song_not_found", "The song isn't in the library.", false),
        ApiReason.NoSource => new(-32015, "no_source", "The song has no original file to split.", false),
        ApiReason.CannotReadAudio => new(-32016, "cannot_read_audio", "Stem Splitter can't read this audio file.", false),
        ApiReason.DiskFull => new(-32017, "disk_full", "There isn't enough space on the disk.", true),
        ApiReason.LibraryUnavailable => new(-32018, "library_unavailable", "The shared library can't be used right now.", true),
        ApiReason.LibraryTooNew => new(-32019, "library_too_new", "The shared library was made by a newer app. Stem Splitter needs an update.", false),
        ApiReason.ApiTooOld => new(-32020, "api_too_old", "This app is too old for this Stem Splitter.", false),
        ApiReason.LibraryMoving => new(-32022, "library_moving", "Sharing was just turned on. Stem Splitter restarts to move the songs.", true),
        ApiReason.SharingOff => new(-32023, "sharing_off", "The user hasn't turned on sharing songs in Stem Splitter.", false),
        _ => new(-32021, "internal", "Something went wrong in Stem Splitter.", true),
    };
}

/// <summary>Refuses a call with one of the contract's reasons. The message never reaches the client; the reason's own sentence does.</summary>
public sealed class ApiRefusedException : Exception
{
    /// <summary>Refuses for <paramref name="reason"/>.</summary>
    public ApiRefusedException(ApiReason reason, Exception? inner = null) : base(ApiError.Of(reason).Reason, inner) => Reason = reason;

    /// <summary>Why.</summary>
    public ApiReason Reason { get; }
}
