using StemSplitter.Core.Jobs;
using StemSplitter.Core.Library;
using LibrarySongState = StemSplitter.Core.Library.SongState;

namespace StemSplitter.Core.LocalApi;

/// <summary>
/// The local API's view of the real library and its one worker. It turns their states and problems into the contract's
/// words, and remembers which app asked for which song: the worker forgets that the moment a song is done, stopped or
/// failed, which is exactly when the app must be told.
/// </summary>
/// <remarks>
/// The library and the worker are given as functions, because the API listens before either exists: while the app is
/// starting only <see cref="CancelAsync"/>, which the contract doesn't let answer <c>starting</c>, looks them up.
/// </remarks>
public sealed class LibrarySongSplitter : ISongSplitter, IDisposable
{
    private readonly Func<StemLibrary> _library;
    private readonly Func<JobManager> _jobs;
    private readonly Func<ApiReason?> _engine;
    private readonly Func<ApiReason?> _sharing;
    private readonly Func<string> _whyOff;
    // Held while a request is passed on and while a change is told, so a change from before a request is never taken for
    // the end of it. The worker is never called back from under its own lock, so the order is always this one, then its.
    private readonly object _gate = new();
    private readonly Dictionary<string, HashSet<string>> _askers = new(StringComparer.Ordinal);
    private IDisposable? _subscription;

    /// <param name="library">The library.</param>
    /// <param name="jobs">The worker.</param>
    /// <param name="engine">Null when a model is loaded, otherwise <see cref="ApiReason.Starting"/> or <see cref="ApiReason.ModelMissing"/>.</param>
    /// <param name="sharing">
    /// Null when sharing is on, otherwise <see cref="ApiReason.SharingOff"/> or <see cref="ApiReason.LibraryMoving"/>. Neither
    /// changes before the app starts again, so they come before everything else, also while the app is starting.
    /// </param>
    /// <param name="whyOff">What stands in the way of turning sharing on, looked up when asked (<see cref="LibrarySharing.WhyOff"/>).</param>
    public LibrarySongSplitter(Func<StemLibrary> library, Func<JobManager> jobs, Func<ApiReason?> engine, Func<ApiReason?>? sharing = null, Func<string>? whyOff = null)
    {
        _whyOff = whyOff ?? (() => "off");
        _sharing = sharing ?? (() => null);
        _library = library;
        _jobs = jobs;
        _engine = engine;
    }

    /// <inheritdoc />
    public event Action<string, SongProgress>? Progress;

    /// <inheritdoc />
    public ApiReason? NotReady
    {
        get
        {
            if (_sharing() is { } sharing) return sharing;
            var engine = _engine();
            if (engine == ApiReason.Starting) return engine;
            return LibraryProblemNow() ?? engine ?? (_jobs().IsPaused ? ApiReason.LiveBusy : null);
        }
    }

    /// <inheritdoc />
    public string WhySharingIsOff() => _whyOff();

    /// <summary>
    /// Why the shared library as a whole can't be used, or null. This is the one place for it: whatever keeps every song
    /// from being split (songs that could not be moved into it for lack of space, a damaged library) becomes
    /// <see cref="ApiReason.LibraryUnavailable"/> here, and <c>status</c> and <c>split</c> both answer with it.
    /// </summary>
    private ApiReason? LibraryProblemNow()
    {
        try
        {
            if (NotMoved) return ApiReason.LibraryUnavailable;
            _library().RequireWritable(); // reads library.json again when it changed
            return null;
        }
        catch (SongLibraryException ex) { return ReasonOf(ex.Problem); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ApiReason.LibraryUnavailable; }
    }

    /// <summary>
    /// This run still uses the older, plain folder although sharing is on. The songs there are not the ones other apps see, so it answers for none.
    /// </summary>
    private bool NotMoved => _library().Options.Layout == LibraryLayout.Plain;

    /// <inheritdoc />
    public IReadOnlyList<SongProgress> QueueOf(string asker) =>
        _sharing() is not null || _engine() == ApiReason.Starting ? []
            : _jobs().SplitQueue(asker).Select(Translate).Where(p => p.State is SongState.Queued or SongState.Splitting).ToList();

    /// <inheritdoc />
    public Task<SongProgress> RequestAsync(string asker, string song, CancellationToken ct) => Task.FromResult(Request(asker, song));

    private SongProgress Request(string asker, string song)
    {
        if (_sharing() is { } sharing) throw new ApiRefusedException(sharing);
        if (_engine() == ApiReason.Starting) throw new ApiRefusedException(ApiReason.Starting);
        var jobs = _jobs();
        if (NotMoved) throw new ApiRefusedException(ApiReason.LibraryUnavailable);
        lock (_gate)
        {
            _subscription ??= jobs.SubscribeSplits(OnChange);
            var problem = LibraryProblemNow();
            // A finished song, and one this app already waits for, answer their state whatever the app is busy with.
            var now = jobs.StatusOf(song);
            if (now?.State == SplitState.Done || now?.Askers?.Contains(asker) == true) return Translate(now);
            if ((problem ?? _engine() ?? (jobs.IsPaused ? ApiReason.LiveBusy : null)) is { } reason) throw new ApiRefusedException(reason);
            // A folder with nothing readable in it isn't a song yet; adding it again repairs it.
            if (now is null || _library().FindSong(song)?.State is null or LibrarySongState.Damaged) throw new ApiRefusedException(ApiReason.SongNotFound);
            if (song.EndsWith("-none", StringComparison.Ordinal)) throw new ApiRefusedException(ApiReason.NoSource); // made of added parts only
            try
            {
                var status = jobs.RequestSplit(song, asker);
                if (status.State != SplitState.Done)
                {
                    if (!_askers.TryGetValue(song, out var askers)) _askers[song] = askers = new HashSet<string>(StringComparer.Ordinal);
                    askers.Add(asker);
                }
                return Translate(status);
            }
            catch (TrackNotFoundException ex) { throw new ApiRefusedException(ApiReason.SongNotFound, ex); }
            catch (SongLibraryException ex) { throw new ApiRefusedException(ReasonOf(ex.Problem), ex); }
        }
    }

    /// <inheritdoc />
    public Task<SongProgress> CancelAsync(string asker, string song, CancellationToken ct) => Task.FromResult(Cancel(asker, song));

    private SongProgress Cancel(string asker, string song)
    {
        var jobs = _jobs();
        lock (_gate)
        {
            jobs.CancelSplit(song, asker);
            var status = jobs.StatusOf(song) ?? throw new ApiRefusedException(ApiReason.SongNotFound);
            var progress = Translate(status);
            // This app hears no more of the song. Its other connections are told that it stopped; when it goes on for
            // somebody else, there is nothing to tell.
            if (Forget(song, asker) && progress.State is not (SongState.Queued or SongState.Splitting)) Progress?.Invoke(asker, progress);
            return progress;
        }
    }

    private void OnChange(SplitStatus told)
    {
        lock (_gate)
        {
            if (!_askers.TryGetValue(told.SongId, out var askers)) return;
            var status = _jobs().StatusOf(told.SongId); // as it is now, which may be after a newer request
            var progress = status is null
                ? new SongProgress(told.SongId, SongState.Failed, 0, 0, Problem: ApiReason.SongNotFound) // deleted
                : Translate(status);
            if (progress.State is not (SongState.Queued or SongState.Splitting)) _askers.Remove(told.SongId);
            foreach (string asker in askers) Progress?.Invoke(asker, progress);
        }
    }

    private bool Forget(string song, string asker)
    {
        if (!_askers.TryGetValue(song, out var askers) || !askers.Remove(asker)) return false;
        if (askers.Count == 0) _askers.Remove(song);
        return true;
    }

    /// <summary>A status in the contract's words. A song nobody asked for is "not finished, and nobody is working on it": stopped.</summary>
    private static SongProgress Translate(SplitStatus s) => new(
        s.SongId,
        s.State switch
        {
            SplitState.Queued => SongState.Queued,
            SplitState.Splitting => SongState.Splitting,
            SplitState.Done => SongState.Done,
            SplitState.Failed => SongState.Failed,
            _ => SongState.Stopped,
        },
        s.Ready, s.Total ?? 0,
        s.State == SplitState.Queued ? Math.Max(1, s.Position ?? 1) : null,
        s.State == SplitState.Failed ? ReasonOf(s.Failure) : null);

    /// <summary>Why a split failed, in the contract's words.</summary>
    internal static ApiReason ReasonOf(SplitFailure? failure) => failure?.Kind switch
    {
        SplitFailureKind.CannotReadAudio => ApiReason.CannotReadAudio,
        SplitFailureKind.DiskFull => ApiReason.DiskFull,
        SplitFailureKind.ModelUnavailable => ApiReason.ModelMissing,
        SplitFailureKind.Library => failure.Problem is { } problem ? ReasonOf(problem) : ApiReason.LibraryUnavailable,
        _ => ApiReason.Internal,
    };

    /// <summary>What the library says is wrong, in the contract's words.</summary>
    internal static ApiReason ReasonOf(LibraryProblem problem) => problem switch
    {
        // All of these end with an update of Stem Splitter, which is what the app tells the person.
        LibraryProblem.ReadOnly or LibraryProblem.TooNew or LibraryProblem.NewerSong or LibraryProblem.UnknownDecoder => ApiReason.LibraryTooNew,
        LibraryProblem.Unreadable => ApiReason.LibraryUnavailable,
        LibraryProblem.DiskFull => ApiReason.DiskFull,
        LibraryProblem.BeingDeleted => ApiReason.SongNotFound,
        LibraryProblem.NoOriginal => ApiReason.NoSource,
        _ => ApiReason.Internal, // OtherModel: the id names a model this app doesn't use, a mistake of whoever added the song
    };

    /// <inheritdoc />
    public void Dispose() => _subscription?.Dispose();
}
