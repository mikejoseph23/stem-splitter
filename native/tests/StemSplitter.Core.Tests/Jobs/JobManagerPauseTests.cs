using StemSplitter.Core.Jobs;

namespace StemSplitter.Core.Tests;

/// <summary>
/// Pausing separation for a live session: the chunk in flight is committed first, so a file chunk can never be running
/// the model while a live window needs it, and nothing new starts until the last lease is disposed.
/// </summary>
public class JobManagerPauseTests
{
    [Fact]
    public async Task Pause_returns_only_after_the_chunk_in_flight_has_been_committed_and_nothing_else_starts()
    {
        using var rig = new JobRig();
        var source = rig.Source(seed: 1, length: 3500); // 4 chunks
        var id = rig.IdOf(source);
        rig.Manager.Submit(source);
        var gate = rig.Separator.Arm();
        rig.Manager.Start();
        gate.WaitEntered(); // chunk 0 is in the model

        var pausing = Task.Run(() => rig.Manager.Pause(TimeSpan.FromSeconds(20)));
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!rig.Manager.IsPaused) // the lease is counted as soon as Pause is called, before it waits
        {
            Assert.True(DateTime.UtcNow < deadline, "Pause was never called");
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(pausing.IsCompleted, "Pause must wait for the chunk in the model");

        gate.Open();
        using var lease = await pausing;
        Assert.Equal(new[] { true, false, false, false }, rig.Library.Info(id).ChunksReady); // chunk 0 is committed

        Thread.Sleep(200);
        Assert.Single(rig.Separator.Calls); // the worker did not start chunk 1
        Assert.True(rig.Manager.WaitIdle(TimeSpan.FromSeconds(5)), "a paused worker counts as idle");
    }

    [Fact]
    public void Separation_carries_on_where_it_left_off_when_the_lease_is_disposed()
    {
        using var rig = new JobRig();
        var source = rig.Source(seed: 2, length: 2500); // 3 chunks
        var id = rig.IdOf(source);
        var lease = rig.Manager.Pause();
        rig.Manager.Submit(source); // queued while paused: decoded and registered, not separated
        rig.Manager.Start();
        Thread.Sleep(200);
        Assert.Empty(rig.Separator.Calls);
        Assert.Equal(JobState.Active, rig.Manager.Status(id).State);

        lease.Dispose();
        rig.WaitIdle();
        Assert.Equal(new[] { 0, 1, 2 }, rig.Log.Chunks(id));
        Assert.True(rig.Library.Info(id).Complete);
        Assert.False(rig.Manager.IsPaused);
    }

    [Fact]
    public void Leases_count_and_disposing_one_twice_releases_it_once()
    {
        using var rig = new JobRig();
        var source = rig.Source(seed: 3, length: 1000);
        rig.Manager.Submit(source);
        rig.Manager.Start();
        rig.WaitIdle();

        var first = rig.Manager.Pause();
        var second = rig.Manager.Pause();
        first.Dispose();
        first.Dispose();
        Assert.True(rig.Manager.IsPaused, "the second lease is still open");
        second.Dispose();
        Assert.False(rig.Manager.IsPaused);
    }

    [Fact]
    public void A_chunk_that_never_finishes_makes_pause_give_up_and_leave_separation_running()
    {
        using var rig = new JobRig();
        rig.Manager.Submit(rig.Source(seed: 4, length: 3000));
        var gate = rig.Separator.Arm();
        rig.Manager.Start();
        gate.WaitEntered();

        Assert.Throws<TimeoutException>(() => rig.Manager.Pause(TimeSpan.FromMilliseconds(100)));
        Assert.False(rig.Manager.IsPaused);
        gate.Open();
        rig.WaitIdle();
    }
}
