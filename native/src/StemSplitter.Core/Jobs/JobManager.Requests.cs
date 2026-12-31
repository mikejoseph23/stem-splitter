using Microsoft.Extensions.Logging;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Library;
using StemSplitter.Core.Models;

namespace StemSplitter.Core.Jobs;

public sealed partial class JobManager
{
    /// <summary>The asker of every song the person opened in this program.</summary>
    public const string UserAsker = "user";

    private readonly List<Action<SplitStatus>> _splitSubs = new();

    /// <inheritdoc />
    public SplitStatus RequestSplit(string songId, string asker)
    {
        ArgumentException.ThrowIfNullOrEmpty(asker);
        var song = _library.FindSong(songId) ?? throw new TrackNotFoundException(songId);
        if (song.State == SongState.Split) return StatusOf(songId) ?? throw new TrackNotFoundException(songId);
        _library.RequireWritable();
        if (!song.CanSplit) throw new SongLibraryException(song.SourceFile is null ? LibraryProblem.NoOriginal : LibraryProblem.NewerSong);
        lock (_gate)
        {
            _errors.Remove(songId);
            if (!_jobs.TryGetValue(songId, out var job))
            {
                _jobs[songId] = job = new Job(songId);
                _order.Insert(0, songId); // behind everything the person opened, and behind earlier requests
                _log.LogInformation("job {Track}: queued for another app, {Ahead} ahead", songId, _jobs.Count - 1);
                if (_thread is not null && _library.GetLockState(songId) == LockState.Other)
                {
                    // Another program is splitting it: watch that at once, not when its turn comes here.
                    job.Reported = song.Split is { } split ? Enumerable.Range(0, split.NumChunks).Where(i => split.ChunksReady[i]).ToHashSet() : new();
                    job.Following = true;
                    EnsureFollowerLocked();
                }
            }
            job.Askers.Add(asker);
            Monitor.PulseAll(_gate);
        }
        NotifySplit(songId);
        return StatusOf(songId) ?? throw new TrackNotFoundException(songId);
    }

    /// <inheritdoc />
    public bool CancelSplit(string songId, string asker)
    {
        lock (_gate)
        {
            if (!_jobs.TryGetValue(songId, out var job) || !job.Askers.Remove(asker)) return false;
            if (job.Askers.Count == 0) DropLocked(songId);
            _log.LogInformation("job {Track}: request taken back, still wanted: {Wanted}", songId, job.Askers.Count > 0);
            Monitor.PulseAll(_gate);
        }
        NotifySplit(songId);
        return true;
    }

    /// <inheritdoc />
    public SplitStatus? StatusOf(string songId)
    {
        lock (_gate)
        {
            if (_library.FindSong(songId) is not { } song) return null;
            int ready = song.Split?.ReadyCount ?? 0;
            int? total = song.Split?.NumChunks;
            if (_jobs.TryGetValue(songId, out var job))
            {
                int ahead = _order.Skip(_order.IndexOf(songId) + 1).Count(id => _jobs.TryGetValue(id, out var other) && !other.Following);
                bool now = job.Following || ahead == 0;
                return new SplitStatus(songId, now ? SplitState.Splitting : SplitState.Queued, ready, total, now ? null : ahead, job.Askers.Order(StringComparer.Ordinal).ToList());
            }
            if (song.State == SongState.Split) return new SplitStatus(songId, SplitState.Done, ready, total);
            if (_errors.TryGetValue(songId, out var failure)) return new SplitStatus(songId, SplitState.Failed, ready, total, Failure: failure);
            if (song.State == SongState.Splitting) return new SplitStatus(songId, SplitState.Splitting, ready, total);
            return new SplitStatus(songId, ready > 0 ? SplitState.Stopped : SplitState.None, ready, total);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<SplitStatus> SplitQueue(string? asker = null)
    {
        lock (_gate)
            return _order.AsEnumerable().Reverse()
                .Where(id => _jobs.TryGetValue(id, out var job) && (asker is null || job.Askers.Contains(asker)))
                .Select(StatusOf).OfType<SplitStatus>().ToList();
    }

    /// <inheritdoc />
    public IDisposable SubscribeSplits(Action<SplitStatus> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (_gate) _splitSubs.Add(handler);
        return new Unsubscriber(() => { lock (_gate) _splitSubs.Remove(handler); });
    }

    private void NotifySplit(string songId)
    {
        lock (_gate) if (_splitSubs.Count == 0) return;
        Post(() =>
        {
            Action<SplitStatus>[] targets;
            lock (_gate) targets = _splitSubs.ToArray();
            var status = StatusOf(songId) ?? new SplitStatus(songId, SplitState.None);
            foreach (var handler in targets) Guarded(() => handler(status));
        });
    }

    private static SplitFailure FailureOf(Exception ex)
    {
        var kind = ex switch
        {
            AudioException => SplitFailureKind.CannotReadAudio,
            SongLibraryException { Problem: LibraryProblem.DiskFull } => SplitFailureKind.DiskFull,
            SongLibraryException or UnauthorizedAccessException => SplitFailureKind.Library,
            EngineException or ModelStoreException => SplitFailureKind.ModelUnavailable,
            IOException when (ex.HResult & 0xFFFF) is 28 or 39 or 112 => SplitFailureKind.DiskFull, // ENOSPC, ERROR_HANDLE_DISK_FULL, ERROR_DISK_FULL
            _ => SplitFailureKind.Other,
        };
        return new SplitFailure(kind, string.IsNullOrEmpty(ex.Message) ? ex.GetType().Name : ex.Message, (ex as SongLibraryException)?.Problem);
    }

    /// <summary>
    /// A song asked for by <see cref="RequestSplit"/>, at its turn: takes the lock, decodes the original and, for a song that
    /// was never split, prepares its files. The worker then picks its first chunk like any other.
    /// </summary>
    private void Open(Job job)
    {
        string id = job.TrackId;
        _log.LogInformation("job {Track}: opening", id);
        if (!_library.AcquireWriter(id))
        {
            StartFollowing(job);
            return;
        }
        var song = _library.FindSong(id) ?? throw new TrackNotFoundException(id);
        if (song.Split is null)
        {
            var separator = Separator();
            if (!id.EndsWith("-" + separator.Name, StringComparison.Ordinal))
                throw new SongLibraryException(LibraryProblem.OtherModel, separator.Name);
            string source = _library.SourcePath(id);
            var decoded = _decoder.DecodeFor(source, null);
            lock (_gate)
            {
                if (!IsCurrent(job) || job.Plan is not null) return; // taken back or deleted meanwhile, or the person opened it
                _library.CreateTrack(new NewTrack(id, song.Label, separator.Name, separator.Sources.ToArray(), decoded.Audio.Length, source,
                    _options.ChunkSamples, Decoder: decoded.Kind));
            }
            Fill(job, decoded);
        }
        else
        {
            Fill(job, _decoder.DecodeFor(_library.SourcePath(id), song.Split.ReadyCount > 0 ? _library.DecoderOf(id) : null));
        }
        NotifySplit(id);
    }

    private void Fill(Job job, DecodeResult decoded)
    {
        var info = _library.Info(job.TrackId);
        var wav = FitLength(decoded.Audio, info.NumSamples);
        _library.EnsurePeaks(job.TrackId, wav);
        lock (_gate)
        {
            if (!IsCurrent(job) || job.Plan is not null) return;
            job.Decoder = decoded.Kind;
            job.Wav = wav;
            job.Plan = new ChunkPlan(info.NumSamples, info.ChunkSamples);
        }
    }

    private bool IsCurrent(Job job)
    {
        lock (_gate) return _jobs.TryGetValue(job.TrackId, out var current) && current == job;
    }

    /// <summary>
    /// Holding the writer lock, before the first chunk and after another process had the lock: the chunks on disk and the
    /// audio in memory must come from the same decoder. Decodes again if they do not, and records the decoder of a track
    /// that has no chunk yet.
    /// </summary>
    private void MatchDecoder(Job job)
    {
        if (job.DecoderMatched) return;
        string id = job.TrackId;
        if (job.Decoder is { } mine)
        {
            var info = _library.Info(id);
            if (info.ReadyCount == 0)
            {
                if (!_library.IsDecoder(id, mine)) _library.SetDecoder(id, mine);
            }
            else if (_library.DecoderOf(id) is var theirs && theirs != mine)
            {
                job.Prepared = null;
                job.Wav = FitLength(_decoder.DecodeFor(_library.SourcePath(id), theirs).Audio, info.NumSamples);
                job.Decoder = theirs;
            }
        }
        job.DecoderMatched = true;
    }
}
