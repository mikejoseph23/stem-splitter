#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;

namespace StemSplitter.Core.Tests;

public class PlayerTransportTests
{
    private const int Sr = PlayerRig.SampleRate;

    [Fact]
    public async Task A_whole_fake_track_plays_from_load_to_ended_with_exact_positions()
    {
        using var rig = new PlayerRig(chunkSamples: 1000);
        var (track, seed) = await rig.LoadAsync(seed: 3, length: 3500); // chunks of 1000, 1000, 1000 and 500
        rig.Jobs.WaitIdle();

        // Loaded: paused at 0, nothing started by itself.
        Assert.Equal(PlayerStatus.Ready, rig.Now.Status);
        Assert.Equal(0, rig.Now.PositionSamples);
        Assert.Equal(3500.0 / Sr, rig.Now.Duration);
        Assert.False(rig.Audio.IsStarted);
        Assert.Equal(0, rig.Audio.QueuedFrames);

        rig.Player.Play();
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);
        Assert.True(rig.Audio.IsStarted);

        long played = 0;
        foreach (int step in new[] { 1, 99, 400, 1000, 250 })
        {
            rig.Tick(step);
            played += step;
            Assert.Equal(played, rig.Now.PositionSamples);
            Assert.Equal((double)played / Sr, rig.Now.Position);
            Assert.Equal(PlayerStatus.Playing, rig.Now.Status);
        }

        rig.Tick(3500 - played - 1);
        Assert.Equal(3499, rig.Now.PositionSamples);
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);

        rig.Tick(1);
        Assert.Equal(PlayerStatus.Ended, rig.Now.Status);
        Assert.Equal(3500, rig.Now.PositionSamples);
        Assert.Equal(rig.Now.Duration, rig.Now.Position);
        Assert.False(rig.Audio.IsStarted);

        // Every sample was played once, in order, stems aligned.
        PlayerRig.AssertAudio(PlayerRig.Expected(seed, 0, 3500), rig.ReadTap(), "the whole track");
        Assert.Equal(0, rig.Audio.Clock.Underruns);
        Assert.Equal(0, rig.Player.Underruns);
    }

    [Fact]
    public async Task Dropouts_are_counted_in_the_snapshot_and_the_end_of_the_track_is_not_one()
    {
        using var rig = new PlayerRig();
        await rig.LoadAsync(2, 150_000);
        rig.Jobs.WaitIdle(); // every chunk separated, so only the feeder can run dry
        rig.Player.Play();
        rig.Tick(1000);
        Assert.Equal(0, rig.Now.Underruns); // everything queued has played: nothing ran dry

        // The device asks for more than the player has queued (a stalled feeder): the shortfall is counted, and the
        // snapshot a reader polls (status, doctor) carries it without waiting for a change event.
        rig.Clock.Advance(TimeSpan.FromSeconds(2));
        rig.Player.Pump();
        Assert.True(rig.Audio.Clock.Underruns > 0);
        long dropouts = rig.Now.Underruns;
        Assert.True(dropouts > 0);
        Assert.Equal(rig.Player.Underruns, dropouts);

        // Playing on to the end adds nothing: the device emptying after the last sample is the track ending.
        for (int i = 0; i < 30 && rig.Now.Status != PlayerStatus.Ended; i++) rig.Tick(10_000);
        Assert.Equal(PlayerStatus.Ended, rig.Now.Status);
        Assert.Equal(dropouts, rig.Now.Underruns);
    }

    [Fact]
    public async Task Loading_does_not_start_playback_and_a_second_load_stops_the_first_and_leaves_the_second_paused()
    {
        using var rig = new PlayerRig();
        var (first, _) = await rig.LoadAsync(1, 3000);
        rig.Jobs.WaitIdle();
        rig.Player.Play();
        rig.Tick(500);
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);

        var (second, seed) = await rig.LoadAsync(2, 2500);
        rig.Jobs.WaitIdle();

        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(second.Id, rig.Now.Track!.Id);
        Assert.Equal(PlayerStatus.Ready, rig.Now.Status);
        Assert.Equal(0, rig.Now.PositionSamples);
        Assert.False(rig.Audio.IsStarted);

        rig.Tick(2000); // time passes: still nothing plays by itself
        Assert.Equal(0, rig.Now.PositionSamples);
        Assert.Equal(PlayerStatus.Ready, rig.Now.Status);

        rig.Player.Play();
        rig.Tick(300);
        Assert.Equal(300, rig.Now.PositionSamples);
        _ = rig.ReadTap();
    }

    [Fact]
    public async Task Pause_freezes_the_position_exactly_and_play_continues_from_it()
    {
        using var rig = new PlayerRig();
        var (_, seed) = await rig.LoadAsync(4, 5000);
        rig.Jobs.WaitIdle();

        rig.Player.Play();
        rig.Tick(777);
        rig.Player.Pause();
        Assert.Equal(PlayerStatus.Paused, rig.Now.Status);
        Assert.Equal(777, rig.Now.PositionSamples);
        Assert.False(rig.Audio.IsStarted);

        rig.Tick(30_000); // a long time paused
        Assert.Equal(777, rig.Now.PositionSamples);

        rig.Player.Play();
        rig.Tick(1223);
        Assert.Equal(2000, rig.Now.PositionSamples);

        // What was heard is the track, with no sample repeated or skipped across the pause.
        PlayerRig.AssertAudio(PlayerRig.Expected(seed, 0, 2000), rig.ReadTap(), "audio across a pause");
    }

    [Fact]
    public async Task Seek_lands_on_the_exact_sample_while_paused_and_while_playing()
    {
        using var rig = new PlayerRig();
        var (_, seed) = await rig.LoadAsync(5, 6000);
        rig.Jobs.WaitIdle();

        rig.Player.Seek(1950.0 / Sr);
        Assert.Equal(1950, rig.Now.PositionSamples);
        Assert.Equal(PlayerStatus.Ready, rig.Now.Status);
        Assert.False(rig.Audio.IsStarted);

        rig.Player.Play();
        rig.Tick(100); // across the chunk boundary at 2000
        Assert.Equal(2050, rig.Now.PositionSamples);
        PlayerRig.AssertAudio(PlayerRig.Expected(seed, 1950, 100), rig.ReadTap(), "audio across a chunk boundary");

        rig.Player.Seek(4321.0 / Sr); // while playing: whatever was queued is never heard
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);
        Assert.Equal(4321, rig.Now.PositionSamples);
        rig.Tick(250);
        Assert.Equal(4571, rig.Now.PositionSamples);
        PlayerRig.AssertAudio(PlayerRig.Expected(seed, 4321, 250), rig.ReadTap(), "audio after a seek");

        rig.Player.Seek(-5); // before the start and past the end are clamped
        Assert.Equal(0, rig.Now.PositionSamples);
        rig.Player.Pause();
        rig.Player.Seek(1e6);
        Assert.Equal(6000, rig.Now.PositionSamples);
    }

    [Fact]
    public async Task The_position_is_the_audio_clock_less_the_reported_output_latency()
    {
        using var rig = new PlayerRig();
        rig.Audio.OutputLatencySeconds = 5000.0 / Sr;
        await rig.LoadAsync(6, 20_000);
        rig.Jobs.WaitIdle();

        rig.Player.Play();
        rig.Tick(3000); // still inside the latency: nothing has been heard yet
        Assert.Equal(0, rig.Now.PositionSamples);
        rig.Tick(4000);
        Assert.Equal(2000, rig.Now.PositionSamples); // 7000 frames left the ring, 5000 of them are still in flight
        rig.Player.Pause();
        Assert.Equal(2000, rig.Now.PositionSamples);
    }

    [Fact]
    public async Task Play_after_the_end_starts_over_and_play_near_the_end_does_too()
    {
        using var rig = new PlayerRig();
        var (_, seed) = await rig.LoadAsync(7, 2500);
        rig.Jobs.WaitIdle();

        rig.Player.Play();
        rig.Tick(2500);
        Assert.Equal(PlayerStatus.Ended, rig.Now.Status);
        _ = rig.ReadTap();

        rig.Player.Play();
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);
        rig.Tick(100);
        Assert.Equal(100, rig.Now.PositionSamples);
        PlayerRig.AssertAudio(PlayerRig.Expected(seed, 0, 100), rig.ReadTap(), "the replay");

        // Paused a few samples from the end (the web version treats the last 50 ms as the end; here the window is 20 samples).
        rig.Player.Pause();
        rig.Player.Seek(2490.0 / Sr);
        rig.Player.Play();
        Assert.Equal(0, rig.Now.PositionSamples);
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);
    }

    [Fact]
    public async Task Seeking_to_the_end_while_playing_ends_playback()
    {
        using var rig = new PlayerRig();
        await rig.LoadAsync(8, 3000);
        rig.Jobs.WaitIdle();
        rig.Player.Play();
        rig.Tick(100);
        rig.Player.Seek(10);
        Assert.Equal(PlayerStatus.Ended, rig.Now.Status);
        Assert.Equal(3000, rig.Now.PositionSamples);
        Assert.False(rig.Audio.IsStarted);
    }

    [Fact]
    public async Task Pause_and_seek_do_nothing_surprising_when_there_is_nothing_to_do()
    {
        using var rig = new PlayerRig();
        rig.Player.Pause(); // nothing loaded, nothing playing
        Assert.Equal(PlayerStatus.Empty, rig.Now.Status);

        var play = Assert.Throws<PlayerRefusedException>(() => rig.Player.Play());
        Assert.Contains("Open a track", play.Message);
        Assert.Throws<PlayerRefusedException>(() => rig.Player.Seek(1));

        await rig.LoadAsync(9, 2000);
        rig.Jobs.WaitIdle();
        rig.Player.Pause(); // loaded but not playing
        Assert.Equal(PlayerStatus.Ready, rig.Now.Status);
    }

    [Fact]
    public async Task The_snapshot_describes_the_track_and_tells_every_change_in_order()
    {
        using var rig = new PlayerRig(startJobs: false);
        var (track, _) = await rig.LoadAsync(10, 2500);

        Assert.Equal(PlayerStatus.Loading, rig.Now.Status); // nothing is separated yet
        Assert.Equal(track.Id, rig.Now.Track!.Id);
        Assert.Equal(3, rig.Now.Track.NumChunks);
        Assert.Equal(new[] { false, false, false }, rig.Now.ChunksReady);
        Assert.Equal(new[] { "drums", "bass" }, rig.Now.Stems.Select(s => s.Name));
        Assert.Equal(PlayerMode.File, rig.Now.Mode);
        Assert.Null(rig.Now.Live);
        Assert.Equal(PlayerMonitor.Off, rig.Now.Monitor);
        Assert.Equal(PlayerRecording.Idle, rig.Now.Recording);
        Assert.Null(rig.Now.Error);
        Assert.Equal(2500.0 / Sr, rig.Now.Track.Duration);
        Assert.Equal(Library.TrackKind.File, rig.Now.Track.Kind);
        Assert.NotNull(rig.Now.Track.Used);

        rig.Jobs.Manager.Start();
        rig.Jobs.WaitIdle();
        Assert.Equal(PlayerStatus.Ready, rig.Now.Status);
        Assert.Equal(new[] { true, true, true }, rig.Now.ChunksReady);
        Assert.True(rig.Now.Track!.Complete);

        rig.Player.Play();
        rig.Tick(2500);

        List<PlayerStatus> statuses;
        lock (rig.Seen) statuses = rig.Seen.Select(s => s.Status).ToList();
        // Loading (opening), Loading (track open), Ready (chunks arrive), Playing, Ended; repeats collapse.
        var distinct = statuses.Where((s, i) => i == 0 || s != statuses[i - 1]).ToList();
        Assert.Equal(new[] { PlayerStatus.Loading, PlayerStatus.Ready, PlayerStatus.Playing, PlayerStatus.Ended }, distinct);
    }

    [Fact]
    public async Task A_failed_load_is_an_error_state_and_the_exception_reaches_the_caller()
    {
        using var rig = new PlayerRig();
        string bad = rig.Jobs.Temp.Combine("bad.bin");
        File.WriteAllText(bad, "bad: not audio");

        var ex = await Assert.ThrowsAnyAsync<Exception>(() => rig.Player.LoadFileAsync(bad));
        Assert.Contains("not audio", ex.Message);
        Assert.Equal(PlayerStatus.Error, rig.Now.Status);
        Assert.Contains("not audio", rig.Now.Error);
        Assert.Throws<PlayerRefusedException>(() => rig.Player.Play());

        // A good file afterwards recovers.
        await rig.LoadAsync(11, 2000);
        Assert.Null(rig.Now.Error);
        Assert.NotEqual(PlayerStatus.Error, rig.Now.Status);
    }

    [Fact]
    public async Task A_load_that_is_overtaken_by_a_later_load_is_dropped()
    {
        using var rig = new PlayerRig();
        var first = rig.Player.LoadFileAsync(rig.Jobs.Source(20, 2000));
        var second = rig.Player.LoadFileAsync(rig.Jobs.Source(21, 2000));
        var a = await first;
        var b = await second;
        rig.Jobs.WaitIdle();

        Assert.Null(a); // superseded before it attached, or it attached and was then replaced; the open track is the last one
        Assert.NotNull(b);
        Assert.Equal(b!.Id, rig.Now.Track!.Id);
    }

    [Fact]
    public async Task The_feeder_thread_keeps_about_a_second_queued_by_itself()
    {
        using var rig = new PlayerRig(chunkSamples: 44100, runFeeder: true);
        await rig.LoadAsync(12, 5 * 44100);
        rig.Jobs.WaitIdle();

        rig.Player.Play();
        Assert.True(rig.Audio.QueuedFrames >= 40_000, "a second is queued when playback starts");

        rig.Clock.Advance(TimeSpan.FromSeconds(0.5)); // half a second plays; the thread tops the queue back up
        rig.WaitUntil(() => rig.Audio.QueuedFrames >= 43_000, "the feeder to top the queue up");
        Assert.True(rig.Audio.QueuedFrames <= 44_100 + 2048);
        Assert.Equal(22050, rig.Now.PositionSamples);

        // Real time passes a little at a time; the thread stays ahead of it all the way to the end.
        const long total = 5 * 44100;
        for (int i = 0; i < 12; i++)
        {
            long remaining = total - rig.Audio.Clock.FramesPlayed;
            if (remaining <= 0) break;
            rig.Clock.Advance(TimeSpan.FromTicks((long)Math.Round(Math.Min(22050, remaining) * 10_000_000.0 / 44100)));
            rig.WaitUntil(
                () => rig.Audio.QueuedFrames >= 43_000 || rig.Audio.Clock.FramesPlayed + rig.Audio.QueuedFrames >= total,
                "the feeder to stay ahead");
            Assert.Equal(0, rig.Audio.Clock.Underruns);
        }
        rig.WaitUntil(() => rig.Now.Status == PlayerStatus.Ended, "the end");
        Assert.Equal(5 * 44100, rig.Now.PositionSamples);
    }
}
