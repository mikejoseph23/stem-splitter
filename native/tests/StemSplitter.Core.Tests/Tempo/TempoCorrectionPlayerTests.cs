#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Handlers;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Player;
using StemSplitter.Core.Tempo;

namespace StemSplitter.Core.Tests.Tempo;

/// <summary>The player's grid in effect: corrections, the count-in on a corrected grid, the snapshot block and the commands.</summary>
public class TempoCorrectionPlayerTests
{
    private const int Sr = PlayerRig.SampleRate;
    private const long T = 22050; // a beat at 120 bpm

    private static BeatGrid Grid(double phase, double confidence = 1, long length = 300_000)
    {
        var beats = new List<double>();
        for (double b = phase; b < length; b += T) beats.Add(b);
        return new BeatGrid(120, confidence, beats, beats.Select(_ => confidence).ToArray(), Sr);
    }

    private static readonly JsonElement None = JsonSerializer.SerializeToElement(new { });

    private static CommandContext Context => new(null, CancellationToken.None);

    [Fact]
    public async Task A_typed_tempo_anchors_at_the_playhead_and_the_count_in_then_clicks_on_its_beats()
    {
        using var rig = new PlayerRig();
        await rig.LoadAsync(90, 300_000);
        rig.Jobs.WaitIdle();
        rig.Player.Seek(1000.0 / Sr);
        rig.Player.SetTempo(new TempoChange { Bpm = 120 });
        Assert.Equal(new PlayerTempo(120, TempoSource.Tapped, null, 0, 4, Math.Round(rig.Player.GridInEffect.Beats[0] / Sr, 4), 0, rig.Now.Tempo!.Revision), rig.Now.Tempo);
        Assert.Equal(1000.0 / Sr, rig.Settings.TrackTempoOf(rig.Now.Track!.Id).AnchorSeconds!.Value, 5);

        rig.Player.SetCountIn(true, 2, null, null);
        rig.Player.Seek(50_000.0 / Sr);
        rig.Player.Play();
        // The grid's next beat after 50 000 is 1000 + 3 beats: the music comes in that far before the click after the last.
        long lead = 2 * T - (1000 + 3 * T - 50_000);
        for (int i = 0; i < 3; i++) rig.Tick(8000);
        rig.Tick(lead - 24_000 - 10);
        Assert.Equal(2, rig.Now.CountIn!.Beat);
        Assert.Equal(50_000, rig.Now.PositionSamples);
        rig.Tick(20);
        Assert.Equal(0, rig.Now.CountIn!.Beat);
        Assert.InRange(rig.Now.PositionSamples, 50_005, 50_015);
    }

    [Fact]
    public async Task Corrections_change_the_grid_and_the_revision_are_kept_for_the_track_and_clear_goes_back_to_the_detected_grid()
    {
        var tempo = new FakeTempoDetector();
        using var rig = new PlayerRig(tempo: tempo);
        var (track, _) = await rig.LoadAsync(91, 300_000);
        tempo.Publish(Grid(1000));
        var detected = rig.Now.Tempo!;
        Assert.Equal(new PlayerTempo(120, TempoSource.Detected, TempoOrigin.Drums, 1, 4, Math.Round(1000.0 / Sr, 4), 0, detected.Revision), detected);

        rig.Player.SetTempo(new TempoChange { Factor = 2, NudgeMs = 10, BeatsPerBar = 3 });
        var corrected = rig.Now.Tempo!;
        Assert.Equal(240, corrected.Bpm);
        Assert.Equal(TempoSource.Tapped, corrected.Source);
        Assert.Equal(TempoOrigin.Drums, corrected.DetectedFrom);
        Assert.Equal(10, corrected.NudgeMs);
        Assert.Equal(3, corrected.BeatsPerBar);
        Assert.Equal(TempoFactor.Double, corrected.Factor);
        Assert.NotEqual(detected.Revision, corrected.Revision);
        Assert.Equal(240, rig.Now.CountIn!.Bpm); // the count-in clicks at the tempo in effect
        Assert.Equal(1000 + 0.010 * Sr, rig.Player.GridInEffect.Beats[0], 6);

        // The same correction again changes nothing, so the revision stays.
        rig.Player.SetTempo(new TempoChange { NudgeMs = 10 });
        Assert.Equal(corrected.Revision, rig.Now.Tempo!.Revision);

        await rig.LoadAsync(92, 50_000);
        Assert.Equal(TempoSource.None, rig.Now.Tempo!.Source);
        await rig.Player.LoadTrackAsync(track.Id);
        tempo.Publish(Grid(1000));
        Assert.Equal(corrected with { Revision = rig.Now.Tempo!.Revision }, rig.Now.Tempo);

        rig.Player.ClearTempo();
        Assert.Equal(TempoSource.Detected, rig.Now.Tempo!.Source);
        Assert.Equal(120, rig.Now.Tempo!.Bpm);
        Assert.Equal(TrackTempo.None, rig.Settings.TrackTempoOf(track.Id));
    }

    [Fact]
    public async Task Bar_starts_here_puts_bar_one_on_the_beat_nearest_the_playhead()
    {
        var tempo = new FakeTempoDetector();
        using var rig = new PlayerRig(tempo: tempo);
        await rig.LoadAsync(93, 300_000);
        tempo.Publish(Grid(1000));
        rig.Player.Seek((1000 + 5.2 * T) / Sr);
        rig.Player.SetTempo(new TempoChange { BarStartHere = true });
        double beat5 = (1000.0 + 5 * T) / Sr;
        Assert.Equal(Math.Round(beat5, 4), rig.Now.Tempo!.BarStart);
        var grid = rig.Player.GridInEffect;
        Assert.Equal(new[] { 1, 5, 9 }, grid.Bars.Take(3));
    }

    [Fact]
    public async Task Each_correction_refuses_with_a_sentence_when_it_cannot_apply()
    {
        using var rig = new PlayerRig();
        var refused = Assert.Throws<PlayerRefusedException>(() => rig.Player.SetTempo(new TempoChange { Bpm = 100 }));
        Assert.Equal(Core.Localization.CoreText.Get("Player.OpenTrackFirst"), refused.Message);
        Assert.Throws<PlayerRefusedException>(() => rig.Player.ReadTempoGrid());
        Assert.Null(rig.Now.Tempo);

        await rig.LoadAsync(94, 50_000);
        Assert.Throws<PlayerRefusedException>(() => rig.Player.SetTempo(new TempoChange()));
        Assert.Throws<PlayerRefusedException>(() => rig.Player.SetTempo(new TempoChange { Bpm = 301 }));
        Assert.Throws<PlayerRefusedException>(() => rig.Player.SetTempo(new TempoChange { Factor = 3 }));
        Assert.Throws<PlayerRefusedException>(() => rig.Player.SetTempo(new TempoChange { BeatsPerBar = 13 }));
        var noGrid = Assert.Throws<PlayerRefusedException>(() => rig.Player.SetTempo(new TempoChange { BarStartHere = true }));
        Assert.Equal(Core.Localization.CoreText.Get("Player.TempoNoGrid"), noGrid.Message);
        rig.Player.SetTempo(new TempoChange { Bpm = 200 });
        Assert.Throws<PlayerRefusedException>(() => rig.Player.SetTempo(new TempoChange { Factor = 2 })); // 400 bpm

        rig.Player.SetLive(new PlayerLive("Music", 4, false));
        Assert.Null(rig.Now.Tempo);
        var live = Assert.Throws<PlayerRefusedException>(() => rig.Player.SetTempo(new TempoChange { Factor = 0.5 }));
        Assert.Equal(StemPlayer.TempoNotLive, live.Message);
        Assert.Equal(StemPlayer.TempoNotLive, Assert.Throws<PlayerRefusedException>(() => rig.Player.ReadTempoGrid()).Message);
    }

    [Fact]
    public async Task The_tempo_block_names_the_factor_on_the_wire_and_a_typed_tempo_resets_it()
    {
        var tempo = new FakeTempoDetector();
        using var rig = new PlayerRig(tempo: tempo);
        await rig.LoadAsync(97, 300_000);
        tempo.Publish(Grid(1000));
        Assert.Equal(TempoFactor.Normal, rig.Now.Tempo!.Factor);
        var set = new TempoSetHandler(new Lazy<IPlayer>(() => rig.Player));

        var halved = (TempoResult)await set.HandleAsync(JsonSerializer.SerializeToElement(new { factor = "half" }), Context);
        Assert.Equal(TempoFactor.Half, halved.Tempo!.Factor);
        Assert.Equal("half", CommandJson.ToElement(halved).GetProperty("tempo").GetProperty("factor").GetString());

        var doubled = (TempoResult)await set.HandleAsync(JsonSerializer.SerializeToElement(new { factor = "double" }), Context);
        Assert.Equal("double", CommandJson.ToElement(doubled).GetProperty("tempo").GetProperty("factor").GetString());
        Assert.Equal("double", CommandJson.ToElement(CommandWire.Snapshot(rig.Now)).GetProperty("tempo").GetProperty("factor").GetString()); // status and subscribe

        // A typed tempo resets half or double (B3), and the snapshot says so.
        var typed = (TempoResult)await set.HandleAsync(JsonSerializer.SerializeToElement(new { bpm = 90 }), Context);
        Assert.Equal("normal", CommandJson.ToElement(typed).GetProperty("tempo").GetProperty("factor").GetString());
        Assert.Equal(TempoFactor.Normal, rig.Now.Tempo!.Factor);
    }

    [Fact]
    public async Task Tempo_grid_returns_the_beats_in_effect_in_seconds_with_the_bars_and_the_trusted_spans()
    {
        var tempo = new FakeTempoDetector();
        using var rig = new PlayerRig(tempo: tempo);
        await rig.LoadAsync(95, 300_000);
        tempo.Publish(Grid(1000));
        var set = new TempoSetHandler(new Lazy<IPlayer>(() => rig.Player));
        var result = (TempoResult)await set.HandleAsync(JsonSerializer.SerializeToElement(new { factor = "half", barStart = "0.5" }), Context);
        Assert.Equal(60, result.Tempo!.Bpm);

        var handler = new TempoGridHandler(new Lazy<IPlayer>(() => rig.Player));
        var grid = (TempoGridResult)await handler.HandleAsync(None, Context);
        var inEffect = rig.Player.GridInEffect;
        Assert.Equal(inEffect.Beats.Select(b => Math.Round(b / Sr, 5)), grid.Beats);
        Assert.Equal(60, grid.Bpm);
        Assert.Equal(rig.Now.Tempo!.Revision, grid.Revision);
        Assert.Equal(Math.Round((1000.0 + T) / Sr, 5), grid.Beats[grid.BarStartIndex!.Value]); // half kept the beat nearest 0.5 s
        Assert.Equal(inEffect.Bars, grid.Bars);
        Assert.Single(grid.Usable);

        await Assert.ThrowsAsync<CommandException>(() => set.HandleAsync(JsonSerializer.SerializeToElement(new { barStart = "soon" }), Context));
    }

    [Fact]
    public async Task Taps_along_with_the_song_while_it_plays_set_the_anchor_as_well_as_the_tempo()
    {
        using var rig = new PlayerRig();
        await rig.LoadAsync(96, 300_000);
        rig.Jobs.WaitIdle();
        rig.Player.Seek(0.1);
        rig.Player.Play();
        var handler = new TempoTapHandler(new Lazy<IPlayer>(() => rig.Player), new TapTempo(), rig.Clock);
        for (int i = 0; i < 4; i++)
        {
            rig.Tick(T); // half a second of the song, and of the clock
            await handler.HandleAsync(None, Context);
        }
        var saved = rig.Settings.TrackTempoOf(rig.Now.Track!.Id);
        Assert.Equal(120, saved.Bpm);
        Assert.InRange(saved.AnchorSeconds!.Value, 2.1 - 0.03, 2.1 + 0.03); // the last tap was heard 2.1 s in
        var grid = rig.Player.GridInEffect;
        Assert.Equal(0.1 * Sr, grid.Beats[grid.NearestBeat(0.1 * Sr)], 0.03 * Sr);
    }

    [Fact]
    public async Task Deleting_a_track_forgets_its_tempo_and_a_start_drops_entries_of_tracks_not_in_the_library()
    {
        using var rig = new PlayerRig();
        var (track, _) = await rig.LoadAsync(97, 50_000);
        rig.Player.SetTempo(new TempoChange { Bpm = 100 });
        rig.Settings.SetTrackTempo("long-gone", new TrackTempo(Bpm: 90));
        Assert.Equal(1, rig.Player.PruneTrackTempos());
        Assert.Equal(new[] { track.Id }, rig.Settings.TrackTempoIds());

        await rig.LoadAsync(98, 50_000);
        rig.Jobs.WaitIdle();
        var delete = new LibraryDeleteHandler(rig.Jobs.Library, new Lazy<Jobs.IJobManager>(() => rig.Jobs.Manager), rig.Settings);
        await delete.HandleAsync(JsonSerializer.SerializeToElement(new { id = track.Id }), Context);
        Assert.Empty(rig.Settings.TrackTempoIds());
    }

    [Fact]
    public async Task A_start_keeps_the_tempo_of_a_song_that_is_still_to_be_moved_into_the_library()
    {
        using var temp = new TempDir("stem-prune");
        Directory.CreateDirectory(temp.Combine("still-there"));
        using var rig = new PlayerRig(otherSongs: temp.Path);
        await rig.LoadAsync(97, 50_000);
        rig.Settings.SetTrackTempo("still-there", new TrackTempo(Bpm: 90));
        rig.Settings.SetTrackTempo("long-gone", new TrackTempo(Bpm: 90));
        Assert.Equal(1, rig.Player.PruneTrackTempos());
        Assert.Equal(new[] { "still-there" }, rig.Settings.TrackTempoIds());
    }
}
