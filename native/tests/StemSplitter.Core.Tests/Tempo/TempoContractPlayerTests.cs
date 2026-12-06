#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Handlers;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Jobs;
using StemSplitter.Core.Library;
using StemSplitter.Core.Localization;
using StemSplitter.Core.Player;
using StemSplitter.Core.Settings;
using StemSplitter.Core.Tempo;

namespace StemSplitter.Core.Tests.Tempo;

/// <summary>
/// What the tempo commands promise a client (the app, the CLI, MCP): the revision, the grid the count-in plans with, taps
/// that carry a phase only while the song is heard, corrections that outlive the track being open, and a sentence for
/// every refusal. Complements <see cref="TempoCorrectionPlayerTests"/> and <see cref="TempoPlayerTests"/>.
/// </summary>
public class TempoContractPlayerTests
{
    private const int Sr = PlayerRig.SampleRate;
    private const long T = 22050; // a beat at 120 bpm

    private static readonly JsonElement None = JsonSerializer.SerializeToElement(new { });

    private static CommandContext Context => new(null, CancellationToken.None);

    private static BeatGrid Grid(double phase, double confidence = 1, long length = 300_000)
    {
        var beats = new List<double>();
        for (double b = phase; b < length; b += T) beats.Add(b);
        return new BeatGrid(120, confidence, beats, beats.Select(_ => confidence).ToArray(), Sr);
    }

    private static Lazy<IPlayer> Lazy(PlayerRig rig) => new(() => rig.Player);

    // -------------------------------------------------------------------------------------------- the revision

    [Fact]
    public async Task The_revision_moves_exactly_when_the_beats_bars_or_trusted_stretches_change()
    {
        var tempo = new FakeTempoDetector();
        using var rig = new PlayerRig(tempo: tempo);
        await rig.LoadAsync(101, 300_000);
        long Rev() => rig.Now.Tempo!.Revision;
        long start = Rev();

        // Detection.
        tempo.Publish(Grid(1000));
        long detected = Rev();
        Assert.NotEqual(start, detected);
        lock (rig.Seen) Assert.Contains(rig.Seen, s => s.Tempo?.Revision == detected); // a client is told (the player thread adds to Seen)
        tempo.Publish(Grid(1000, confidence: 0.8)); // the same beats, a different confidence: nothing to redraw
        Assert.Equal(detected, Rev());
        tempo.Publish(Grid(1000, length: 400_000)); // more beats as more chunks are analysed
        long longer = Rev();
        Assert.NotEqual(detected, longer);

        // Corrections: each change moves it once, the same correction again does not.
        rig.Player.SetTempo(new TempoChange { NudgeMs = 10 });
        long nudged = Rev();
        Assert.NotEqual(longer, nudged);
        rig.Player.SetTempo(new TempoChange { NudgeMs = 10 });
        Assert.Equal(nudged, Rev());
        rig.Player.SetTempo(new TempoChange { BeatsPerBar = 3 });
        long threes = Rev();
        Assert.NotEqual(nudged, threes);
        rig.Player.SetTempo(new TempoChange { BeatsPerBar = 3 });
        Assert.Equal(threes, Rev());
        rig.Player.Seek((1000 + 5.2 * T) / Sr);
        rig.Player.SetTempo(new TempoChange { BarStartHere = true });
        long bar = Rev();
        Assert.NotEqual(threes, bar);
        rig.Player.SetTempo(new TempoChange { BarStartHere = true });
        Assert.Equal(bar, Rev());
        rig.Player.SetTempo(new TempoChange { Factor = 2 });
        long doubled = Rev();
        Assert.NotEqual(bar, doubled);
        rig.Player.SetTempo(new TempoChange { Factor = 2 });
        Assert.Equal(doubled, Rev());

        // Moving about does not touch the grid.
        rig.Player.Seek(0.5);
        rig.Player.SetSpeed(0.75);
        rig.Player.Play();
        rig.Tick(4000);
        Assert.Equal(doubled, Rev());
        rig.Player.Pause();

        // Back to the detected grid; clearing what is already clear changes nothing.
        rig.Player.ClearTempo();
        long cleared = Rev();
        Assert.NotEqual(doubled, cleared);
        rig.Player.ClearTempo();
        Assert.Equal(cleared, Rev());
        Assert.Equal(TempoSource.Detected, rig.Now.Tempo!.Source);
    }

    [Fact]
    public async Task Tempo_grid_returns_the_beats_the_count_in_plans_with_detected_and_corrected()
    {
        var tempo = new FakeTempoDetector();
        using var rig = new PlayerRig(tempo: tempo);
        await rig.LoadAsync(102, 300_000);
        rig.Jobs.WaitIdle();
        tempo.Publish(Grid(1000));
        var handler = new TempoGridHandler(Lazy(rig));

        foreach (var correction in new TempoChange?[] { null, new TempoChange { NudgeMs = 10 }, new TempoChange { Factor = 2 } })
        {
            if (correction is not null) rig.Player.SetTempo(correction);
            var wire = (TempoGridResult)await handler.HandleAsync(None, Context);
            var planned = rig.Player.GridInEffect.AsBeatGrid()!;
            Assert.Equal(planned.Beats.Select(b => Math.Round(b / Sr, 5)), wire.Beats);
            Assert.Equal(rig.Now.Tempo!.Revision, wire.Revision);

            // A client that plans from the wire beats lands where the player does.
            var fromWire = new BeatGrid(wire.Bpm!.Value, 1, wire.Beats.Select(b => b * Sr).ToArray(), wire.Beats.Select(_ => 1.0).ToArray(), Sr);
            foreach (long pos in new long[] { 30_000, 50_000, 77_777, 120_500, 200_000 })
            {
                var a = CountInMath.Plan(pos, 4, null, planned, Sr, 1, 0);
                var b = CountInMath.Plan(pos, 4, null, fromWire, Sr, 1, 0);
                Assert.False(a.PreRoll);
                Assert.InRange(b.Start, a.Start - 1, a.Start + 1); // the wire rounds a beat to a fifth of a sample
                Assert.Equal(a.BeatFrames, b.BeatFrames);
                Assert.InRange(b.LeadFrames, a.LeadFrames - 1, a.LeadFrames + 1);
            }
        }

        // And the player does count in on that plan: the music comes in when the plan says.
        rig.Player.SetCountIn(true, 2, null, null);
        var plan = CountInMath.Plan(50_000, 2, null, rig.Player.GridInEffect.AsBeatGrid(), Sr, 1, 0);
        rig.Player.Seek(50_000.0 / Sr);
        rig.Player.Play();
        long remaining = plan.LeadFrames - 10;
        while (remaining > 0)
        {
            long step = Math.Min(8000, remaining);
            rig.Tick(step);
            remaining -= step;
        }
        Assert.NotEqual(0, rig.Now.CountIn!.Beat);
        rig.Tick(20);
        Assert.Equal(0, rig.Now.CountIn!.Beat);
        Assert.InRange(rig.Now.PositionSamples, plan.Start + 5, plan.Start + 15);
    }

    // -------------------------------------------------------------------------------------------------- taps

    [Fact]
    public async Task Taps_while_playing_over_a_detected_grid_anchor_on_its_beat_within_30_ms_of_where_they_were_heard()
    {
        var tempo = new FakeTempoDetector();
        using var rig = new PlayerRig(tempo: tempo);
        await rig.LoadAsync(103, 300_000);
        rig.Jobs.WaitIdle();
        tempo.Publish(Grid(1000));
        rig.Player.Seek((1000 + 0.02 * Sr) / Sr); // each tap lands 20 ms after a beat
        rig.Player.Play();
        var handler = new TempoTapHandler(Lazy(rig), new TapTempo(), rig.Clock);
        var heard = new List<double>();
        for (int i = 0; i < 4; i++)
        {
            rig.Tick(T);
            await handler.HandleAsync(None, Context);
            heard.Add(rig.Now.Position);
        }
        var saved = rig.Settings.TrackTempoOf(rig.Now.Track!.Id);
        Assert.Equal(120, saved.Bpm);
        double anchor = saved.AnchorSeconds!.Value;
        Assert.InRange(anchor, heard[^1] - 0.03, heard[^1] + 0.03);
        Assert.InRange(Math.Abs(Math.IEEERemainder(anchor * Sr - 1000, T)), 0, 1); // on a detected beat, not on the tap
        var grid = rig.Player.GridInEffect;
        foreach (double h in heard)
            Assert.True(Math.Abs(grid.Beats[grid.NearestBeat(h * Sr)] - h * Sr) <= 0.03 * Sr, $"a beat within 30 ms of the tap heard at {h:0.000} s");
    }

    [Fact]
    public async Task Taps_while_paused_set_the_tempo_but_no_phase_of_their_own()
    {
        var tempo = new FakeTempoDetector();
        using var rig = new PlayerRig(tempo: tempo);
        var (track, _) = await rig.LoadAsync(104, 300_000);
        rig.Jobs.WaitIdle();
        var handler = new TempoTapHandler(Lazy(rig), new TapTempo(), rig.Clock);

        // No detected grid: the phase is the playhead, whenever the taps came.
        rig.Player.Seek(0.8);
        for (int i = 0; i < 4; i++)
        {
            await handler.HandleAsync(None, Context);
            rig.Clock.Advance(TimeSpan.FromMilliseconds(500));
        }
        var saved = rig.Settings.TrackTempoOf(track.Id);
        Assert.InRange(saved.Bpm!.Value, 119, 121);
        Assert.Equal(0.8, saved.AnchorSeconds!.Value, 4);
        Assert.Equal(PlayerStatus.Ready, rig.Now.Status);

        // A detected grid: the phase is its beat nearest the playhead.
        rig.Player.ClearTempo();
        tempo.Publish(Grid(1000));
        rig.Player.Seek((1000 + 3.3 * T) / Sr);
        rig.Clock.Advance(TimeSpan.FromSeconds(10)); // the old taps are forgotten
        for (int i = 0; i < 4; i++)
        {
            await handler.HandleAsync(None, Context);
            rig.Clock.Advance(TimeSpan.FromMilliseconds(500));
        }
        saved = rig.Settings.TrackTempoOf(track.Id);
        Assert.Equal(Math.Round((1000.0 + 3 * T) / Sr, 5), saved.AnchorSeconds!.Value);
    }

    // ------------------------------------------------------------------------------------- close and reopen

    [Fact]
    public async Task A_nudge_moves_every_beat_by_the_same_amount_and_is_still_there_when_the_track_is_opened_again()
    {
        var tempo = new FakeTempoDetector();
        using var rig = new PlayerRig(tempo: tempo);
        var (track, _) = await rig.LoadAsync(105, 300_000);
        tempo.Publish(Grid(1000));
        var before = rig.Player.GridInEffect.Beats.ToArray();
        rig.Player.SetTempo(new TempoChange { NudgeMs = -15 });
        var nudged = rig.Player.GridInEffect.Beats;
        Assert.Equal(before.Length, nudged.Count);
        Assert.All(before.Zip(nudged), p => Assert.Equal(-0.015 * Sr, p.Second - p.First, 6));

        await rig.LoadAsync(106, 50_000); // closes the first
        Assert.Equal(0, rig.Now.Tempo!.NudgeMs);
        await rig.Player.LoadTrackAsync(track.Id);
        Assert.Equal(-15, rig.Now.Tempo!.NudgeMs); // saved, and applied before anything is detected again
        tempo.Publish(Grid(1000));
        var reopened = rig.Player.GridInEffect.Beats;
        Assert.Equal(before.Length, reopened.Count);
        Assert.All(before.Zip(reopened), p => Assert.Equal(-0.015 * Sr, p.Second - p.First, 6));

        // The settings file has it too, for the next time the app starts.
        using var again = new SettingsStore(rig.Paths, new SettingsStoreOptions { FlushDelay = TimeSpan.Zero });
        Assert.Equal(-15, again.TrackTempoOf(track.Id).NudgeMs);
    }

    [Fact]
    public async Task A_typed_tempo_anchors_on_the_detected_beat_nearest_the_playhead_and_is_steady_through_it()
    {
        var tempo = new FakeTempoDetector();
        using var rig = new PlayerRig(tempo: tempo);
        await rig.LoadAsync(107, 300_000);
        tempo.Publish(Grid(1000));
        rig.Player.Seek((1000.0 + 3 * T + 2000) / Sr);
        rig.Player.SetTempo(new TempoChange { Bpm = 118 });
        double anchor = rig.Settings.TrackTempoOf(rig.Now.Track!.Id).AnchorSeconds!.Value * Sr;
        Assert.Equal(1000 + 3 * T, anchor, 0);
        var grid = rig.Player.GridInEffect;
        Assert.Equal(anchor, grid.Beats[grid.NearestBeat(anchor)], 0);
        double period = 60.0 * Sr / 118;
        Assert.All(grid.Beats.Zip(grid.Beats.Skip(1)), p => Assert.Equal(period, p.Second - p.First, 4));
    }

    // ----------------------------------------------------------------------------------- pruning on start

    [Fact]
    public async Task Starting_the_player_drops_the_tempo_of_tracks_no_longer_in_the_library_and_keeps_the_rest()
    {
        using var rig = new PlayerRig();
        var (track, _) = await rig.LoadAsync(108, 50_000);
        rig.Settings.SetTrackTempo(track.Id, new TrackTempo(Bpm: 100, AnchorSeconds: 0.1));
        rig.Settings.SetTrackTempo("long-gone", new TrackTempo(Bpm: 90, NudgeMs: 5));
        using var fresh = new StemPlayer(rig.Jobs.Library, rig.Jobs.Manager, rig.Audio, rig.Settings, rig.Tier, new PlayerOptions { RunFeeder = false });
        fresh.Start();
        rig.WaitUntil(() => rig.Settings.TrackTempoIds().Count == 1, "the saved tempo of a track that is gone to be dropped");
        Assert.Equal([track.Id], rig.Settings.TrackTempoIds());
        Assert.Equal(100, rig.Settings.TrackTempoOf(track.Id).Bpm);
    }

    // ---------------------------------------------------------------------------------------------- refusals

    private static async Task AssertEachRefuses(PlayerRig rig, string sentence, string? clearContains = null)
    {
        var set = new TempoSetHandler(Lazy(rig));
        var grid = new TempoGridHandler(Lazy(rig));
        var clear = new TempoClearHandler(Lazy(rig));
        var setArgs = JsonSerializer.SerializeToElement(new { bpm = 100 });
        var a = await Assert.ThrowsAsync<PlayerRefusedException>(() => set.HandleAsync(setArgs, Context));
        var b = await Assert.ThrowsAsync<PlayerRefusedException>(() => grid.HandleAsync(None, Context));
        var c = await Assert.ThrowsAsync<PlayerRefusedException>(() => clear.HandleAsync(None, Context));
        Assert.Equal(sentence, a.Message);
        Assert.Equal(sentence, b.Message);
        if (clearContains is null) Assert.Equal(sentence, c.Message);
        else Assert.Contains(clearContains, c.Message);
        Assert.All(new[] { a.Message, b.Message, c.Message }, m => Assert.EndsWith(".", m));
    }

    [Fact]
    public async Task With_no_track_every_tempo_command_says_to_open_one()
    {
        using var rig = new PlayerRig();
        await AssertEachRefuses(rig, CoreText.Get("Player.OpenTrackFirst"));
        Assert.Null(rig.Now.Tempo);
    }

    [Fact]
    public async Task In_a_live_session_every_tempo_command_says_it_works_on_a_track()
    {
        using var rig = new PlayerRig();
        await rig.LoadAsync(109, 50_000);
        rig.Player.SetLive(new PlayerLive("Music", 4, false));
        // tempo.clear shares the count-in's sentence here (both say "live session"); set and grid have their own.
        await AssertEachRefuses(rig, StemPlayer.TempoNotLive, clearContains: "live session");
        var tap = new TempoTapHandler(Lazy(rig), new TapTempo(), rig.Clock);
        var refused = await Assert.ThrowsAsync<PlayerRefusedException>(() => tap.HandleAsync(None, Context));
        Assert.Contains("live session", refused.Message);
        Assert.Null(rig.Now.Tempo);
    }

    [Fact]
    public async Task While_a_track_is_still_opening_every_tempo_command_says_so_and_works_once_it_is_open()
    {
        using var rig = new PlayerRig();
        using var gate = new GatedOpen(rig.Jobs.Manager);
        using var player = new StemPlayer(rig.Jobs.Library, gate, rig.Audio, rig.Settings, rig.Tier, new PlayerOptions { RunFeeder = false });
        var opening = player.LoadFileAsync(rig.Jobs.Source(110, 50_000));
        Assert.Equal(PlayerStatus.Loading, player.Current.Status);

        var set = new TempoSetHandler(new Lazy<IPlayer>(() => player));
        var grid = new TempoGridHandler(new Lazy<IPlayer>(() => player));
        var clear = new TempoClearHandler(new Lazy<IPlayer>(() => player));
        string sentence = CoreText.Get("Player.StillOpening");
        Assert.Equal(sentence, (await Assert.ThrowsAsync<PlayerRefusedException>(() => set.HandleAsync(JsonSerializer.SerializeToElement(new { bpm = 100 }), Context))).Message);
        Assert.Equal(sentence, (await Assert.ThrowsAsync<PlayerRefusedException>(() => grid.HandleAsync(None, Context))).Message);
        Assert.Equal(sentence, (await Assert.ThrowsAsync<PlayerRefusedException>(() => clear.HandleAsync(None, Context))).Message);
        Assert.Null(player.Current.Tempo);

        gate.Release();
        await opening;
        var result = (TempoResult)await set.HandleAsync(JsonSerializer.SerializeToElement(new { bpm = 100 }), Context);
        Assert.Equal(100, result.Tempo!.Bpm);
    }

    /// <summary>A job manager whose <c>Submit</c> waits to be released, so a track can be held in "opening".</summary>
    private sealed class GatedOpen(IJobManager inner) : IJobManager, IDisposable
    {
        private readonly ManualResetEventSlim _open = new(false);

        public void Release() => _open.Set();

        public TrackInfo Submit(string sourcePath, string? title = null, string? trackId = null)
        {
            if (!_open.Wait(TimeSpan.FromSeconds(30))) throw new TimeoutException("the test never opened the track");
            return inner.Submit(sourcePath, title, trackId);
        }

        public TrackInfo Resume(string trackId) => inner.Resume(trackId);

        public void SetPriority(string trackId, int chunk) => inner.SetPriority(trackId, chunk);

        public IDisposable Subscribe(string? trackId, Action<JobEvent> handler) => inner.Subscribe(trackId, handler);

        public JobStatus Status(string trackId) => inner.Status(trackId);

        public string? ActiveTrack => inner.ActiveTrack;

        public void DeleteTrack(string trackId) => inner.DeleteTrack(trackId);

        public IDisposable Pause(TimeSpan? timeout = null) => inner.Pause(timeout);

        public bool IsPaused => inner.IsPaused;

        public void Dispose() => _open.Set();
    }
}
