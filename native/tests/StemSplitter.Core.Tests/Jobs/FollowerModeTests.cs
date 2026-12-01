using StemSplitter.Core.Jobs;
using StemSplitter.Core.Library;

namespace StemSplitter.Core.Tests;

/// <summary>
/// Follower mode: another process (a second library instance on the same folder) is the writer, and the job manager
/// watches <c>meta.json</c> instead of computing, then takes over if the writer goes away.
/// </summary>
public class FollowerModeTests
{
    private static void Eventually(Func<bool> condition, string what, int seconds = 20)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException($"timed out waiting for {what}");
            Thread.Sleep(10);
        }
    }

    private static StemLibrary OtherProcess(JobRig rig) =>
        new(rig.Root, new StemLibraryOptions { LockHeartbeat = TimeSpan.FromHours(1) }); // it never refreshes, so we can age its lock by hand

    private static void CommitByOther(StemLibrary other, string id, int index, int seed = 1)
    {
        var (start, end) = other.ChunkBounds(id, index);
        other.WriteChunk(id, index, LibraryKit.Stems(2, start, (int)(end - start), seed));
    }

    [Fact]
    public void Follows_a_track_another_process_is_writing_and_announces_only_new_chunks()
    {
        using var rig = new JobRig();
        using var other = OtherProcess(rig);
        var source = rig.Source(1, 5000);
        var id = rig.IdOf(source);
        other.CreateTrack(LibraryKit.Track(id, source));
        CommitByOther(other, id, 0); // finished before we looked: never announced

        rig.Manager.Submit(source);
        rig.Manager.Start();
        Eventually(() => rig.Manager.IsFollowing(id), "the manager to start following");
        Assert.Empty(rig.Log.All);

        CommitByOther(other, id, 1);
        CommitByOther(other, id, 2);
        rig.Log.WaitFor(es => es.Count(e => e.Type == JobEventType.ChunkReady) >= 2, "chunks 1 and 2");
        CommitByOther(other, id, 3);
        CommitByOther(other, id, 4); // the last one completes the track and the other process lets go
        rig.Log.WaitForDone(id);

        Assert.Equal(new[] { 1, 2, 3, 4 }, rig.Log.Chunks(id));
        Assert.Single(rig.Log.For(id), e => e.Type == JobEventType.Done);
        Assert.Empty(rig.Order); // we never separated anything
        Assert.False(rig.Manager.IsFollowing(id));
        Assert.Equal(JobState.Done, rig.Manager.Status(id).State);
        Assert.Equal(LockState.None, rig.Library.GetLockState(id));
    }

    [Fact]
    public void Takes_over_when_the_other_writer_goes_stale_and_computes_only_what_is_missing()
    {
        using var rig = new JobRig();
        using var other = OtherProcess(rig);
        var source = rig.Source(1, 5000);
        var id = rig.IdOf(source);
        other.CreateTrack(LibraryKit.Track(id, source));
        CommitByOther(other, id, 0);

        rig.Manager.Submit(source);
        rig.Manager.Start();
        Eventually(() => rig.Manager.IsFollowing(id), "the manager to start following");
        CommitByOther(other, id, 1); // flagged by the other before it dies
        rig.Log.WaitFor(es => es.Any(e => e.Index == 1), "chunk 1");

        // The other process is killed: its lock stops being refreshed and ages past 60 seconds.
        File.SetLastWriteTimeUtc(Path.Combine(rig.Root, id, "writer.lock"), DateTime.UtcNow.AddMinutes(-5));
        rig.Log.WaitForDone(id);
        rig.WaitIdle();

        Assert.Equal(new[] { 2, 3, 4 }, rig.Order.Select(o => o.Index)); // chunks 0 and 1 were the other's work
        Assert.Equal(new[] { 1, 2, 3, 4 }, rig.Log.Chunks(id));
        Assert.True(rig.Library.IsComplete(id));
        Assert.Equal(LockState.None, rig.Library.GetLockState(id));
    }

    [Fact]
    public void Takes_over_straight_away_when_the_lock_it_finds_is_already_stale()
    {
        using var rig = new JobRig();
        using var other = OtherProcess(rig);
        var source = rig.Source(1, 3000);
        var id = rig.IdOf(source);
        other.CreateTrack(LibraryKit.Track(id, source, samples: 3000));
        CommitByOther(other, id, 0);
        File.SetLastWriteTimeUtc(Path.Combine(rig.Root, id, "writer.lock"), DateTime.UtcNow.AddMinutes(-5));

        rig.Manager.Submit(source);
        rig.Manager.Start();
        rig.WaitIdle();

        Assert.Equal(new[] { 1, 2 }, rig.Order.Select(o => o.Index));
        Assert.True(rig.Library.IsComplete(id));
    }

    [Fact]
    public void A_lock_taken_over_mid_chunk_means_the_chunk_is_discarded_and_the_track_is_followed()
    {
        using var rig = new JobRig();
        using var other = OtherProcess(rig);
        var source = rig.Source(1, 4000);
        var id = rig.IdOf(source);
        var lockFile = Path.Combine(rig.Root, id, "writer.lock");
        bool tookOver = false;
        rig.Separator.OnChunk = (seed, index) =>
        {
            if (index != 1 || tookOver) return;
            tookOver = true;
            // While we compute chunk 1 our lock ages out and the other process takes the track.
            File.SetLastWriteTimeUtc(lockFile, DateTime.UtcNow.AddMinutes(-5));
            Assert.True(other.AcquireWriter(id));
        };

        rig.Manager.Submit(source);
        rig.Manager.Start();
        Eventually(() => rig.Manager.IsFollowing(id), "the manager to follow after losing the lock");

        // Our chunk 1 was thrown away: nothing was flagged, and the new holder's files were not touched.
        Assert.True(other.Info(id).ChunksReady[0]);
        Assert.False(other.Info(id).ChunksReady[1]);
        Assert.Equal(new[] { 0 }, rig.Log.Chunks(id));

        for (int i = 1; i < 4; i++) CommitByOther(other, id, i);
        rig.Log.WaitForDone(id);
        Assert.Equal(new[] { 0, 1, 2, 3 }, rig.Log.Chunks(id));
        Assert.Equal(new[] { (1, 0), (1, 1) }, rig.Order); // we computed 0 and tried 1; the other did the rest
        Assert.True(rig.Library.IsComplete(id));
    }

    [Fact]
    public void Stops_following_when_the_track_is_deleted()
    {
        using var rig = new JobRig();
        using var other = OtherProcess(rig);
        var source = rig.Source(1, 3000);
        var id = rig.IdOf(source);
        other.CreateTrack(LibraryKit.Track(id, source, samples: 3000));

        rig.Manager.Submit(source);
        rig.Manager.Start();
        Eventually(() => rig.Manager.IsFollowing(id), "the manager to start following");
        other.Delete(id);
        Eventually(() => !rig.Manager.IsFollowing(id) && rig.Manager.ActiveTrack is null, "the manager to drop the deleted track");
        Assert.Empty(rig.Log.All);
        Assert.False(rig.Library.Has(id));
    }
}
