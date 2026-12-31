using Microsoft.Extensions.Logging;
using StemSplitter.Core.Library;

namespace StemSplitter.Core.Jobs;

public sealed partial class JobManager
{
    private Thread? _follower;

    /// <summary>True while another process is the writer of this track and this manager is watching it instead of computing.</summary>
    public bool IsFollowing(string trackId)
    {
        lock (_gate) return _jobs.TryGetValue(trackId, out var job) && job.Following;
    }

    private void EnsureFollowerLocked()
    {
        if (_follower is null && !_stop)
        {
            _follower = new Thread(FollowLoop) { Name = "stem-follow", IsBackground = true };
            _follower.Start();
        }
    }

    /// <summary>Another process writes this track: watch <c>meta.json</c> instead of computing.</summary>
    private void StartFollowing(Job job)
    {
        var id = job.TrackId;
        var ready = _library.TryInfo(id)?.ChunksReady ?? []; // the other process may still be preparing the song
        if (_library.FindSong(id) is null)
        {
            lock (_gate) if (IsCurrent(job)) DropLocked(id);
            NotifySplit(id);
            return;
        }
        lock (_gate)
        {
            if (!IsCurrent(job)) return;
            _log.LogInformation("job {Track}: another program is splitting it", id);
            job.DecoderMatched = false;
            job.Reported = Enumerable.Range(0, ready.Count).Where(i => ready[i]).ToHashSet();
            job.Following = true;
            EnsureFollowerLocked();
            Monitor.PulseAll(_gate);
        }
        NotifySplit(id);
    }

    private void FollowLoop()
    {
        while (true)
        {
            List<Job> followers;
            lock (_gate)
            {
                followers = _jobs.Values.Where(j => j.Following).ToList();
                if (_stop || followers.Count == 0)
                {
                    _follower = null;
                    return;
                }
            }
            foreach (var job in followers)
            {
                try
                {
                    PollFollower(job);
                }
                catch (Exception ex)
                {
                    _log.LogError(ex, "following {Track} failed", job.TrackId);
                }
            }
            lock (_gate)
            {
                if (!_stop) Monitor.Wait(_gate, _options.FollowPoll);
            }
        }
    }

    /// <summary>Announces flags that appeared since the last look, in index order.</summary>
    private void Announce(Job job, TrackInfo info)
    {
        for (int i = 0; i < info.ChunksReady.Count; i++)
        {
            if (!info.ChunksReady[i] || !job.Reported.Add(i)) continue;
            Emit(new JobEvent(JobEventType.ChunkReady, job.TrackId, i));
        }
    }

    private void FinishFollowed(Job job)
    {
        lock (_gate)
        {
            if (!_jobs.TryGetValue(job.TrackId, out var current) || current != job) return;
            DropLocked(job.TrackId);
        }
        _log.LogInformation("job {Track}: done by another program", job.TrackId);
        Emit(new JobEvent(JobEventType.Done, job.TrackId));
        TryEvict();
    }

    private void PollFollower(Job job)
    {
        var id = job.TrackId;
        try
        {
            if (_library.TryInfo(id) is not { } info)
            {
                if (_library.FindSong(id) is null) throw new TrackNotFoundException(id);
                if (_library.GetLockState(id) is LockState.None or LockState.Stale) StopFollowing(job); // it gave up before the first chunk
                return;
            }
            Announce(job, info);
            if (info.Complete)
            {
                FinishFollowed(job);
                return;
            }
            if (_library.GetLockState(id) is not (LockState.None or LockState.Stale)) return; // the other process is still at it
            if (!_library.AcquireWriter(id)) return;
            info = _library.Info(id); // flags committed just before it let go
            Announce(job, info);
            if (info.Complete)
            {
                _library.ReleaseWriter(id);
                FinishFollowed(job);
                return;
            }
        }
        catch (TrackNotFoundException) // deleted by the other process
        {
            lock (_gate) if (IsCurrent(job)) DropLocked(id);
            NotifySplit(id);
            return;
        }
        StopFollowing(job); // we are the writer now: the worker takes it from here
    }

    private void StopFollowing(Job job)
    {
        lock (_gate)
        {
            if (!IsCurrent(job)) return;
            job.Following = false;
            Monitor.PulseAll(_gate);
        }
    }
}
