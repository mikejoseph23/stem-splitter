#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Handlers;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Player;
using StemSplitter.Core.Tempo;
using StemSplitter.Core.Tests.Tempo;

namespace StemSplitter.Core.Tests;

/// <summary>Loops on the player's grid in effect: snapping, loop.bars, shift and scale, the snapshot's snap and bars, and the loop saved per track.</summary>
public class LoopSnapPlayerTests
{
    private const int Sr = PlayerRig.SampleRate;
    private const long T = 22050;     // a beat at 120 bpm
    private const long Phase = 1000;  // the first beat
    private const long Length = 400_000;
    private static readonly long Lead = BeatSnap.LeadSamples(Sr);

    private static double S(long sample) => (double)sample / Sr;

    /// <summary>Where an edge on beat <paramref name="k"/> sits.</summary>
    private static long Edge(int k) => Phase + k * T - Lead;

    private static BeatGrid Grid(double confidence = 1)
    {
        var beats = new List<double>();
        for (double b = Phase; b < Length; b += T) beats.Add(b);
        return new BeatGrid(120, confidence, beats, beats.Select(_ => confidence).ToArray(), Sr);
    }

    private static CommandContext Context => new(null, CancellationToken.None);

    private static JsonElement Args(object o) => JsonSerializer.SerializeToElement(o);

    private static async Task<(PlayerRig Rig, FakeTempoDetector Tempo, PlayerTrack Track)> OpenAsync(int seed, bool grid = true)
    {
        var tempo = new FakeTempoDetector();
        var rig = new PlayerRig(chunkSamples: 50_000, tempo: tempo);
        var (track, _) = await rig.LoadAsync(seed, Length);
        rig.Jobs.WaitIdle();
        if (grid) tempo.Publish(Grid());
        return (rig, tempo, track);
    }

    [Fact]
    public async Task Loop_set_snaps_its_ends_by_the_setting_or_as_asked_and_the_snapshot_says_what_they_sit_on()
    {
        var (rig, _, _) = await OpenAsync(120);
        using var _rig = rig;

        // The default setting is beat: both ends go just before their nearest beat. 4 to 12 are bar starts: 2 bars.
        rig.Player.SetLoop(S(Phase + 4 * T + 1500), S(Phase + 12 * T - 700));
        Assert.Equal(new PlayerLoop(S(Edge(4)), S(Edge(12)), true, LoopSnap.Bar, 2), rig.Now.Loop);

        rig.Player.SetLoop(S(Phase + 5 * T + 100), S(Phase + 7 * T), LoopSnap.Off);
        Assert.Equal(new PlayerLoop(S(Phase + 5 * T + 100), S(Phase + 7 * T), true), rig.Now.Loop);

        rig.Player.SetLoop(S(Phase + 5 * T + 100), S(Phase + 7 * T + 100), LoopSnap.Bar);
        Assert.Equal(new PlayerLoop(S(Edge(4)), S(Edge(8)), true, LoopSnap.Bar, 1), rig.Now.Loop);

        rig.Player.SetLoop(S(Phase + 5 * T + 100), S(Phase + 7 * T + 100));
        Assert.Equal(new PlayerLoop(S(Edge(5)), S(Edge(7)), true, LoopSnap.Beat, null), rig.Now.Loop);

        // Both on the same beat: the end moves to the next one.
        rig.Player.SetLoop(S(Phase + 9 * T - 1000), S(Phase + 9 * T + 1000));
        Assert.Equal(new PlayerLoop(S(Edge(9)), S(Edge(10)), true, LoopSnap.Beat, null), rig.Now.Loop);

        rig.Settings.LoopSnap = LoopSnap.Off;
        rig.Player.SetLoop(S(Phase + 5 * T + 100), S(Phase + 7 * T + 100));
        Assert.Equal(new PlayerLoop(S(Phase + 5 * T + 100), S(Phase + 7 * T + 100), true), rig.Now.Loop);
    }

    [Fact]
    public async Task With_no_trusted_grid_a_loop_is_left_where_it_was_put()
    {
        var (rig, tempo, _) = await OpenAsync(121, grid: false);
        using var _rig = rig;
        rig.Player.SetLoop(S(Phase + 5 * T + 100), S(Phase + 7 * T + 100), LoopSnap.Bar);
        Assert.Equal(new PlayerLoop(S(Phase + 5 * T + 100), S(Phase + 7 * T + 100), true), rig.Now.Loop);

        tempo.Publish(Grid(confidence: 0.2));
        rig.Player.SetLoop(S(Phase + 5 * T + 100), S(Phase + 7 * T + 100));
        Assert.Equal(LoopSnap.Off, rig.Now.Loop!.Snap);
        Assert.Equal(S(Phase + 5 * T + 100), rig.Now.Loop.Start);
    }

    [Fact]
    public async Task Loop_bars_counts_bars_from_the_playhead_or_from_a_time_and_refuses_with_no_grid()
    {
        var (rig, tempo, _) = await OpenAsync(122);
        using var _rig = rig;
        var bars = new LoopBarsHandler(new Lazy<IPlayer>(() => rig.Player));

        rig.Settings.LoopSnap = LoopSnap.Bar;
        rig.Player.Seek(S(Phase + 6 * T + 10));
        var result = (LoopResult)await bars.HandleAsync(Args(new { count = 2 }), Context);
        Assert.Equal(new PlayerLoop(S(Edge(4)), S(Edge(12)), true, LoopSnap.Bar, 2), result.Loop);

        result = (LoopResult)await bars.HandleAsync(Args(new { count = 1, from = S(Phase + 9 * T) }), Context);
        Assert.Equal(new PlayerLoop(S(Edge(8)), S(Edge(12)), true, LoopSnap.Bar, 1), result.Loop);

        // With snap set to beat it starts on the beat; 2 bars of beats from the third beat still read "2 bars".
        rig.Settings.LoopSnap = LoopSnap.Beat;
        rig.Player.SetLoopBars(2);
        Assert.Equal(new PlayerLoop(S(Edge(6)), S(Edge(14)), true, LoopSnap.Beat, 2), rig.Now.Loop);

        var past = Assert.Throws<PlayerRefusedException>(() => rig.Player.SetLoopBars(8)); // not 8 bars of beats left after beat 6
        Assert.Contains("8 bars", past.Message);
        Assert.Throws<PlayerRefusedException>(() => rig.Player.SetLoopBars(0));
        Assert.Throws<PlayerRefusedException>(() => rig.Player.SetLoopBars(BeatSnap.MaxBars + 1));

        tempo.Publish(Grid(confidence: 0.2));
        var none = await Assert.ThrowsAsync<PlayerRefusedException>(() => bars.HandleAsync(Args(new { count = 4 }), Context));
        Assert.Contains("Tap the tempo", none.Message);
    }

    [Fact]
    public async Task Shift_and_scale_stay_on_the_grid_and_carry_a_playhead_that_was_inside_the_loop()
    {
        var (rig, _, _) = await OpenAsync(123);
        using var _rig = rig;
        rig.Player.SetLoop(S(Edge(4)), S(Edge(8)), LoopSnap.Bar);
        rig.Player.Seek(S(Edge(4) + 5000));
        rig.Player.Play();
        rig.Tick(1000);

        rig.Player.ShiftLoop(forward: true);
        Assert.Equal(new PlayerLoop(S(Edge(8)), S(Edge(12)), true, LoopSnap.Bar, 1), rig.Now.Loop);
        Assert.Equal(Edge(8) + 6000, rig.Now.PositionSamples); // the same place in the bar
        rig.Tick(1000);
        Assert.Equal(Edge(8) + 7000, rig.Now.PositionSamples);

        rig.Player.ScaleLoop(doubled: true);
        Assert.Equal(new PlayerLoop(S(Edge(8)), S(Edge(16)), true, LoopSnap.Bar, 2), rig.Now.Loop);
        Assert.Equal(Edge(8) + 7000, rig.Now.PositionSamples); // still inside: not moved

        rig.Player.Seek(S(Edge(13) + 100));
        rig.Player.ScaleLoop(doubled: false); // past the new end: back into the loop at the same place in the bar
        Assert.Equal(new PlayerLoop(S(Edge(8)), S(Edge(12)), true, LoopSnap.Bar, 1), rig.Now.Loop);
        Assert.Equal(Edge(9) + 100, rig.Now.PositionSamples);

        rig.Player.Pause();
        rig.Player.ShiftLoop(forward: false);
        Assert.Equal(new PlayerLoop(S(Edge(4)), S(Edge(8)), true, LoopSnap.Bar, 1), rig.Now.Loop);
        Assert.Equal(Edge(5) + 100, rig.Now.PositionSamples);

        // A loop that is off moves without the playhead.
        rig.Player.SetLoopOn(false);
        rig.Player.ShiftLoop(forward: true);
        Assert.Equal(Edge(5) + 100, rig.Now.PositionSamples);

        rig.Player.ClearLoop();
        Assert.Throws<PlayerRefusedException>(() => rig.Player.ShiftLoop(true));
        Assert.Throws<PlayerRefusedException>(() => rig.Player.ScaleLoop(true));
    }

    [Fact]
    public async Task A_correction_keeps_the_loop_where_it_is_and_works_out_snap_and_bars_again()
    {
        var (rig, _, _) = await OpenAsync(124);
        using var _rig = rig;
        rig.Player.SetLoop(S(Edge(4)), S(Edge(12)), LoopSnap.Bar);
        var before = rig.Now.Loop!;

        rig.Player.SetTempo(new TempoChange { NudgeMs = 10 });
        Assert.Equal(before with { Snap = LoopSnap.Off, Bars = null }, rig.Now.Loop);

        rig.Player.SetTempo(new TempoChange { NudgeMs = 0, Factor = 2 });
        Assert.Equal(before with { Bars = 4 }, rig.Now.Loop); // the same loop is 4 bars of the doubled grid

        rig.Player.ClearTempo();
        Assert.Equal(before, rig.Now.Loop);
    }

    [Fact]
    public async Task The_last_loop_is_saved_with_the_track_and_comes_back_turned_off()
    {
        var (rig, tempo, track) = await OpenAsync(125);
        using var _rig = rig;
        rig.Player.SetLoop(S(Edge(4)), S(Edge(12)), LoopSnap.Bar);
        var saved = new SavedLoop(Math.Round(S(Edge(4)), 6), Math.Round(S(Edge(12)), 6));
        Assert.Equal(saved, rig.Settings.TrackTempoOf(track.Id).Loop);
        Assert.Equal(TempoSource.Detected, rig.Now.Tempo!.Source); // a saved loop is not a correction
        Assert.False(rig.Settings.TrackTempoOf(track.Id).IsCorrected);

        rig.Player.SetLoopOn(false);
        rig.Player.SetLoopOn(true);
        Assert.Equal(saved, rig.Settings.TrackTempoOf(track.Id).Loop);

        // Corrections and their clearing leave the loop saved.
        rig.Player.SetTempo(new TempoChange { BeatsPerBar = 3 });
        rig.Player.ClearTempo();
        Assert.Equal(new TrackTempo(Loop: saved), rig.Settings.TrackTempoOf(track.Id));
        rig.Settings.RemoveTrackTempo(track.Id);
        Assert.Equal(saved, rig.Settings.TrackTempoOf(track.Id).Loop);

        await rig.LoadAsync(126, 50_000);
        Assert.Null(rig.Now.Loop); // a track with no saved loop

        await rig.Player.LoadTrackAsync(track.Id);
        var back = rig.Now.Loop!;
        Assert.Equal(new PlayerLoop(S(Edge(4)), S(Edge(12)), false), back); // off, and off the grid until it is detected again
        var announced = rig.Seen.Count;
        tempo.Publish(Grid());
        Assert.Equal(new PlayerLoop(S(Edge(4)), S(Edge(12)), false, LoopSnap.Bar, 2), rig.Now.Loop);
        Assert.True(rig.Seen.Count > announced); // the change of snap was announced

        rig.Player.ClearLoop();
        Assert.Null(rig.Settings.TrackTempoOf(track.Id).Loop);
        Assert.DoesNotContain(track.Id, rig.Settings.TrackTempoIds()); // nothing left to keep
        await rig.LoadAsync(127, 50_000);
        await rig.Player.LoadTrackAsync(track.Id);
        Assert.Null(rig.Now.Loop);

        rig.Settings.SetTrackLoop(track.Id, saved);
        rig.Settings.ForgetTrackTempo(track.Id);
        Assert.Equal(TrackTempo.None, rig.Settings.TrackTempoOf(track.Id));
    }

    [Fact]
    public async Task The_saved_loop_and_the_snap_setting_round_trip_through_the_settings_file()
    {
        var (rig, _, track) = await OpenAsync(128, grid: false);
        using var _rig = rig;
        rig.Settings.SetTrackTempo(track.Id, new TrackTempo(Bpm: 90, AnchorSeconds: 0.5));
        rig.Settings.SetTrackLoop(track.Id, new SavedLoop(1.25, 3.5));
        rig.Settings.SetTrackTempo(track.Id, new TrackTempo(Bpm: 91, AnchorSeconds: 0.5)); // a correction keeps the loop
        var entry = rig.Settings.GetNode(Settings.SettingsStore.TempoTracksKey)![track.Id]!;
        Assert.Equal(1.25, entry["loop"]!["start"]!.GetValue<double>());
        Assert.Equal(3.5, entry["loop"]!["end"]!.GetValue<double>());
        Assert.Equal(new TrackTempo(Bpm: 91, AnchorSeconds: 0.5, Loop: new SavedLoop(1.25, 3.5)), rig.Settings.TrackTempoOf(track.Id));
        rig.Settings.SetTrackLoop(track.Id, null);
        Assert.Equal(new TrackTempo(Bpm: 91, AnchorSeconds: 0.5), rig.Settings.TrackTempoOf(track.Id));

        // An unreadable loop reads as none.
        rig.Settings.SetNode(Settings.SettingsStore.TempoTracksKey, System.Text.Json.Nodes.JsonNode.Parse($"{{\"{track.Id}\": {{\"loop\": {{\"start\": 4, \"end\": 2}}}}}}"));
        Assert.Null(rig.Settings.TrackTempoOf(track.Id).Loop);

        Assert.Equal(LoopSnap.Beat, rig.Settings.LoopSnap);
        var set = new SettingsSetHandler(rig.Settings, new Lazy<IPlayer>(() => rig.Player));
        var result = (SettingsResult)await set.HandleAsync(Args(new { loopSnap = "bar" }), Context);
        Assert.Equal("bar", result.LoopSnap);
        Assert.Equal(LoopSnap.Bar, rig.Settings.LoopSnap);
        var get = (SettingsResult)await new SettingsGetHandler(rig.Settings).HandleAsync(Args(new { }), Context);
        Assert.Equal("bar", get.LoopSnap);
        await Assert.ThrowsAsync<CommandException>(() => set.HandleAsync(Args(new { loopSnap = "sixteenth" }), Context));
        await set.HandleAsync(Args(new { loopSnap = "beat" }), Context);
        Assert.Null(rig.Settings.GetNode(Settings.SettingsStore.LoopSnapKey)); // the default is not written
    }

    [Fact]
    public async Task The_loop_commands_parse_their_words_and_refuse_with_a_sentence_in_live_mode_and_with_no_track()
    {
        var tempo = new FakeTempoDetector();
        using var rig = new PlayerRig(chunkSamples: 50_000, tempo: tempo);
        Assert.Throws<PlayerRefusedException>(() => rig.Player.SetLoopBars(4));
        Assert.Throws<PlayerRefusedException>(() => rig.Player.ShiftLoop(true));

        await rig.LoadAsync(129, Length);
        rig.Jobs.WaitIdle();
        tempo.Publish(Grid());
        var player = new Lazy<IPlayer>(() => rig.Player);

        var set = (LoopResult)await new LoopSetHandler(player).HandleAsync(Args(new { start = S(Phase + 5 * T), end = S(Phase + 7 * T + 100), snap = "bar" }), Context);
        Assert.Equal(new PlayerLoop(S(Edge(4)), S(Edge(8)), true, LoopSnap.Bar, 1), set.Loop);
        await Assert.ThrowsAsync<CommandException>(() => new LoopSetHandler(player).HandleAsync(Args(new { start = 1.0, snap = "triplet" }), Context));

        var shifted = (LoopResult)await new LoopShiftHandler(player).HandleAsync(Args(new { direction = "forward" }), Context);
        Assert.Equal(S(Edge(8)), shifted.Loop!.Start);
        var scaled = (LoopResult)await new LoopScaleHandler(player).HandleAsync(Args(new { change = "double" }), Context);
        Assert.Equal(S(Edge(16)), scaled.Loop!.End);

        rig.Player.SetLive(new PlayerLive("System", 8, false));
        foreach (var refuse in new Action[] { () => rig.Player.SetLoopBars(4), () => rig.Player.ShiftLoop(true), () => rig.Player.ScaleLoop(false), () => rig.Player.SetLoop(1, 2, LoopSnap.Bar) })
            Assert.Equal(StemPlayer.LoopNotLive, Assert.Throws<PlayerRefusedException>(refuse).Message);
    }
}
