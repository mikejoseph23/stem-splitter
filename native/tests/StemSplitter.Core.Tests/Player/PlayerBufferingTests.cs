#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Jobs;
using StemSplitter.Core.Player;

namespace StemSplitter.Core.Tests;

/// <summary>A separator that holds one chunk back until the test lets it go, so "not separated yet" lasts as long as the test needs.</summary>
internal sealed class HeldChunk : IDisposable
{
    private readonly ManualResetEventSlim _release = new(false);

    public HeldChunk(int index) => Index = index;

    public int Index { get; }

    public void Attach(FakeSeparator separator) =>
        separator.OnChunk = (_, chunk) =>
        {
            if (chunk == Index && !_release.Wait(TimeSpan.FromSeconds(30))) throw new TimeoutException("the test never released the chunk");
        };

    public void Release() => _release.Set();

    public void Dispose()
    {
        _release.Set();
    }
}

public class PlayerBufferingTests
{
    private const int Sr = PlayerRig.SampleRate;

    [Fact]
    public async Task Playing_into_an_unseparated_chunk_buffers_and_resumes_by_itself_with_no_gap()
    {
        var held = new HeldChunk(2);
        using var rig = new PlayerRig(held: held);
        var (track, seed) = await rig.LoadAsync(30, 4000); // four chunks; the third is held back
        rig.WaitChunk(track.Id, 1);

        rig.Player.Play();
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status); // the first two chunks are queued
        rig.Tick(1500);
        Assert.Equal(1500, rig.Now.PositionSamples);
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);

        rig.Tick(500); // everything queued has played; the next chunk is not there
        Assert.Equal(PlayerStatus.Buffering, rig.Now.Status);
        Assert.Equal(2000, rig.Now.PositionSamples);
        Assert.False(rig.Audio.IsStarted);

        rig.Idle(10_000); // time passes while waiting: the position does not move and nothing underruns
        Assert.Equal(2000, rig.Now.PositionSamples);
        Assert.Equal(PlayerStatus.Buffering, rig.Now.Status);
        Assert.Equal(0, rig.Audio.Clock.Underruns);

        held.Release();
        rig.Jobs.WaitIdle();
        rig.Player.Pump(); // the feeder notices on its own tick
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);
        Assert.True(rig.Audio.IsStarted);
        Assert.Equal(2000, rig.Now.PositionSamples);

        rig.Tick(2000);
        Assert.Equal(PlayerStatus.Ended, rig.Now.Status);
        PlayerRig.AssertAudio(PlayerRig.Expected(seed, 0, 4000), rig.ReadTap(), "audio across a buffering stall");
        Assert.Equal(0, rig.Player.Underruns);
    }

    [Fact]
    public async Task Buffering_asks_the_job_manager_for_the_chunk_it_is_waiting_on()
    {
        var held = new HeldChunk(1); // chunk 1 is held: the worker is busy with it and chunks 2 and 3 wait behind it
        using var rig = new PlayerRig(held: held);
        var (track, seed) = await rig.LoadAsync(31, 4000);
        rig.WaitChunk(track.Id, 0);
        rig.WaitUntil(() => rig.Jobs.Separator.Calls.Count >= 2, "the worker to reach the held chunk");

        rig.Player.Seek(3100.0 / Sr); // paused, into a region that is not separated: ask for it now
        Assert.Equal(PlayerStatus.Ready, rig.Now.Status);
        held.Release();
        rig.Jobs.WaitIdle();

        // chunk 0, the held chunk 1, then the one the player asked for (3), then the wrap to 2.
        Assert.Equal(new[] { 0, 1, 3, 2 }, rig.Jobs.Separator.Calls.Select(c => c.Index).ToArray());
        rig.Player.Play();
        rig.Tick(900);
        Assert.Equal(4000, rig.Now.PositionSamples);
        Assert.Equal(PlayerStatus.Ended, rig.Now.Status);
        PlayerRig.AssertAudio(PlayerRig.Expected(seed, 3100, 900), rig.ReadTap(), "audio from the sought position");
    }

    [Fact]
    public async Task Seeking_while_playing_into_an_unseparated_region_buffers_then_resumes_at_the_exact_sample()
    {
        var held = new HeldChunk(3);
        using var rig = new PlayerRig(held: held);
        var (track, seed) = await rig.LoadAsync(32, 4000);
        rig.WaitChunk(track.Id, 2);

        rig.Player.Play();
        rig.Tick(300);
        rig.Player.Seek(3100.0 / Sr); // chunk 3 is held back
        Assert.Equal(PlayerStatus.Buffering, rig.Now.Status);
        Assert.Equal(3100, rig.Now.PositionSamples);
        Assert.False(rig.Audio.IsStarted);
        _ = rig.ReadTap();

        rig.Idle(5000);
        Assert.Equal(3100, rig.Now.PositionSamples);

        held.Release();
        rig.Jobs.WaitIdle();
        rig.Player.Pump();
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);
        rig.Tick(400);
        Assert.Equal(3500, rig.Now.PositionSamples);
        PlayerRig.AssertAudio(PlayerRig.Expected(seed, 3100, 400), rig.ReadTap(), "audio after buffering on a seek");
    }

    [Fact]
    public async Task Play_before_the_first_chunk_exists_waits_and_then_plays()
    {
        var held = new HeldChunk(0);
        using var rig = new PlayerRig(held: held);
        await rig.LoadAsync(33, 2500);
        Assert.Equal(PlayerStatus.Loading, rig.Now.Status); // nothing separated yet

        rig.Player.Play();
        Assert.Equal(PlayerStatus.Buffering, rig.Now.Status);
        held.Release();
        rig.Jobs.WaitIdle();
        rig.Player.Pump();
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);
        rig.Tick(100);
        Assert.Equal(100, rig.Now.PositionSamples);
    }

    [Fact]
    public async Task Pausing_while_buffering_keeps_the_player_from_resuming_by_itself()
    {
        var held = new HeldChunk(1);
        using var rig = new PlayerRig(held: held);
        var (track, _) = await rig.LoadAsync(34, 3000);
        rig.WaitChunk(track.Id, 0);

        rig.Player.Play();
        rig.Tick(1000);
        Assert.Equal(PlayerStatus.Buffering, rig.Now.Status);
        rig.Player.Pause();
        Assert.Equal(PlayerStatus.Paused, rig.Now.Status);

        held.Release();
        rig.Jobs.WaitIdle();
        rig.Player.Pump();
        Assert.Equal(PlayerStatus.Paused, rig.Now.Status);
        Assert.False(rig.Audio.IsStarted);
    }

    [Fact]
    public async Task A_separation_error_while_buffering_stops_the_player_with_the_reason()
    {
        using var rig = new PlayerRig(configure: sep => sep.FailOn = (_, index) => index == 1);
        var (track, _) = await rig.LoadAsync(35, 3000);
        rig.WaitChunk(track.Id, 0);
        rig.Jobs.WaitIdle();

        rig.Player.Play();
        rig.Tick(1000);
        rig.Player.Pump();
        Assert.Equal(PlayerStatus.Error, rig.Now.Status);
        Assert.Contains("boom", rig.Now.Error);
        Assert.False(rig.Audio.IsStarted);
        Assert.Throws<PlayerRefusedException>(() => rig.Player.Play());
    }

    [Fact]
    public async Task Chunks_that_finish_are_reported_in_the_snapshot_as_they_arrive()
    {
        var held = new HeldChunk(1);
        using var rig = new PlayerRig(held: held);
        var (track, _) = await rig.LoadAsync(36, 3000);
        rig.WaitChunk(track.Id, 0);
        rig.WaitUntil(() => rig.Now.ChunksReady.Count > 0 && rig.Now.ChunksReady[0], "the player to see the first chunk"); // the flag is set before the event is raised
        rig.Jobs.Manager.FlushEvents(TimeSpan.FromSeconds(5));
        Assert.Equal(new[] { true, false, false }, rig.Now.ChunksReady);
        Assert.False(rig.Now.Track!.Complete);

        held.Release();
        rig.Jobs.WaitIdle();
        Assert.Equal(new[] { true, true, true }, rig.Now.ChunksReady);
        Assert.True(rig.Now.Track!.Complete);
    }

    [Fact]
    public async Task On_the_cpu_tier_a_track_splits_first_and_play_is_refused_until_it_is_complete()
    {
        var cpu = new TierPolicy(HardwareTier.Cpu, false, false, "This machine separates at 1.0x realtime, so a track is split first and played when it is done.", "No live capture here.");
        var held = new HeldChunk(1);
        using var rig = new PlayerRig(tier: cpu, held: held);
        var (track, seed) = await rig.LoadAsync(37, 3000);
        rig.WaitChunk(track.Id, 0);
        // The library flags a chunk before the manager raises its event, so flushing the events can return first on a busy
        // machine; wait for the player to have seen it.
        rig.WaitUntil(() => rig.Now.ChunksReady.Count > 0 && rig.Now.ChunksReady[0], "the player to see the first chunk");
        rig.Jobs.Manager.FlushEvents(TimeSpan.FromSeconds(5));

        Assert.Equal(PlayerStatus.Splitting, rig.Now.Status);
        Assert.Equal(HardwareTier.Cpu, rig.Now.Tier);
        Assert.Equal(new[] { true, false, false }, rig.Now.ChunksReady); // progress
        var refused = Assert.Throws<PlayerRefusedException>(() => rig.Player.Play());
        Assert.Equal(cpu.PlayWhileSplittingReason, refused.Message);
        Assert.Equal(PlayerStatus.Splitting, rig.Now.Status);
        Assert.False(rig.Audio.IsStarted);

        rig.Player.Seek(2000.0 / Sr); // moving the playhead is fine
        Assert.Equal(2000, rig.Now.PositionSamples);

        held.Release();
        rig.Jobs.WaitIdle();
        Assert.Equal(PlayerStatus.Ready, rig.Now.Status);
        rig.Player.Play();
        rig.Tick(1000);
        Assert.Equal(PlayerStatus.Ended, rig.Now.Status);
        PlayerRig.AssertAudio(PlayerRig.Expected(seed, 2000, 1000), rig.ReadTap(), "audio after the split");
    }

    [Fact]
    public async Task A_separation_error_while_splitting_on_the_cpu_tier_is_an_error_state()
    {
        var cpu = new TierPolicy(HardwareTier.Cpu, false, false, "split first", "no live");
        using var rig = new PlayerRig(tier: cpu, configure: sep => sep.FailOn = (_, index) => index == 1);
        await rig.LoadAsync(38, 3000);
        rig.Jobs.WaitIdle();
        Assert.Equal(PlayerStatus.Error, rig.Now.Status);
        Assert.Contains("boom", rig.Now.Error);
    }

    [Fact]
    public async Task A_tier_that_arrives_late_changes_what_is_allowed()
    {
        var held = new HeldChunk(1);
        using var rig = new PlayerRig(tier: TierPolicy.Unmeasured, held: held);
        var (track, _) = await rig.LoadAsync(39, 3000);
        rig.WaitChunk(track.Id, 0);
        // The library flags a chunk before the manager raises its event, so a flush alone can return first; wait for the player to see it.
        rig.WaitUntil(() => rig.Now.ChunksReady.Count > 0 && rig.Now.ChunksReady[0], "the player to see the first chunk");
        rig.Jobs.Manager.FlushEvents(TimeSpan.FromSeconds(5));
        Assert.Equal(PlayerStatus.Splitting, rig.Now.Status); // not measured yet: nothing plays while splitting

        rig.Tier.Set(TierPolicyHolder.Gpu);
        Assert.Equal(PlayerStatus.Ready, rig.Now.Status);
        Assert.Equal(HardwareTier.Gpu, rig.Now.Tier);
        rig.Player.Play();
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);
    }
}
