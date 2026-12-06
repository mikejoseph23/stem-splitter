#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Localization;
using StemSplitter.Core.Player;
using StemSplitter.Core.Tempo;
using StemSplitter.Core.Tests.Tempo;

namespace StemSplitter.Core.Tests;

/// <summary>
/// The loop commands end to end: JSON arguments through the command bus to the player on a detected grid, and the loop
/// the snapshot shows back. A 120 bpm track (a beat is 22050 samples, the first at 1000, bars of four) unless a test says
/// otherwise; <see cref="LoopSnapPlayerTests"/> has the rules one at a time on the player.
/// </summary>
public class LoopCommandBusTests
{
    private const int Sr = PlayerRig.SampleRate;
    private const long T = 22050;     // a beat at 120 bpm
    private const long Phase = 1000;  // the first beat
    private const long Length = 400_000;
    private static readonly long Lead = BeatSnap.LeadSamples(Sr);

    private static double S(long sample) => (double)sample / Sr;

    /// <summary>Where an edge on beat <paramref name="k"/> of the 120 bpm grid sits.</summary>
    private static long Edge(int k) => Phase + k * T - Lead;

    private static async Task<(PlayerRig Rig, PlayerBus Bus)> OpenAsync(int seed, BeatGrid? grid, long length = Length, double? minLoopSeconds = null)
    {
        var tempo = new FakeTempoDetector();
        var rig = minLoopSeconds is { } min
            ? new PlayerRig(chunkSamples: 50_000, tempo: tempo, minLoopSeconds: min)
            : new PlayerRig(chunkSamples: 50_000, tempo: tempo);
        await rig.LoadAsync(seed, length);
        rig.Jobs.WaitIdle();
        if (grid is not null) tempo.Publish(grid);
        return (rig, new PlayerBus(rig));
    }

    private static BeatGrid Steady(double confidence = 1) => TestGrids.Steady(Phase, T, Length, confidence: confidence);

    // ------------------------------------------------------------------------------------------------ snapping

    [Theory]
    [InlineData("beat")]
    [InlineData("bar")]
    [InlineData("off")]
    [InlineData(null)] // the loop.snap setting decides, and its default is beat
    public async Task Setting_the_start_and_then_the_end_lands_on_beats_on_bars_or_exactly_where_asked(string? snap)
    {
        var (rig, bus) = await OpenAsync(200, Steady());
        using var _rig = rig;
        long asked1 = Phase + 5 * T + 100, asked2 = Phase + 7 * T + 100; // 100 samples after beat 5, and after beat 7

        // The I key, then the O key: each its own command, the second keeping the first's start.
        var afterStart = await bus.Loop("loop.set", new { start = S(asked1), snap });
        var afterEnd = await bus.Loop("loop.set", new { end = S(asked2), snap });

        var expected = snap switch
        {
            "bar" => new PlayerLoop(S(Edge(4)), S(Edge(8)), true, LoopSnap.Bar, 1),            // the nearest bar starts: 4 and 8
            "off" => new PlayerLoop(S(asked1), S(asked2), true),                                // exactly where asked
            _ => new PlayerLoop(S(Edge(5)), S(Edge(7)), true, LoopSnap.Beat, null),            // the nearest beats, a little before
        };
        Assert.Equal(expected, afterEnd);
        Assert.Equal(expected, rig.Now.Loop);
        Assert.Equal(expected.Start, afterStart!.Start); // the start snapped when it was set, before there was an end
        Assert.Equal(S(Length), afterStart.End);         // and the end was the track's, left alone
        // A snapped edge sits a few milliseconds before its beat, so the wrap's fade misses the hit.
        if (snap != "off") Assert.Equal(Lead, Phase + (snap == "bar" ? 4 : 5) * T - (long)Math.Round(expected.Start * Sr));
    }

    [Fact]
    public async Task Both_ends_in_one_call_and_the_setting_set_by_the_bus_snap_the_same_way()
    {
        var (rig, bus) = await OpenAsync(201, Steady());
        using var _rig = rig;
        var loop = await bus.Loop("loop.set", new { start = S(Phase + 5 * T + 100), end = S(Phase + 7 * T + 100), snap = "bar" });
        Assert.Equal(new PlayerLoop(S(Edge(4)), S(Edge(8)), true, LoopSnap.Bar, 1), loop);

        // Both ends near the same beat: the minimum length holds, so the end goes to the next beat.
        loop = await bus.Loop("loop.set", new { start = S(Phase + 9 * T - 500), end = S(Phase + 9 * T + 500) });
        Assert.Equal(new PlayerLoop(S(Edge(9)), S(Edge(10)), true, LoopSnap.Beat, null), loop);

        Assert.Contains("sixteenth", await bus.Fail("loop.set", new { start = 1.0, snap = "sixteenth" }));
        Assert.Equal(loop, rig.Now.Loop); // a refused command leaves the loop alone
    }

    [Theory]
    [InlineData(false)] // no grid has been detected at all
    [InlineData(true)]  // one has, but its confidence is under BeatGrid.Usable
    public async Task With_no_trusted_grid_loop_set_behaves_as_in_2_0_1_whatever_snap_asks(bool lowConfidenceGrid)
    {
        var (rig, bus) = await OpenAsync(202, lowConfidenceGrid ? Steady(confidence: 0.2) : null);
        using var _rig = rig;
        var (reference, referenceBus) = await OpenAsync(203, null); // the reference: a player that has no tempo code involved
        using var _reference = reference;

        // The expectations of PlayerLoopTests / LoopMathTests.Resolve, one call after another, with every snap word.
        foreach (string? snap in new string?[] { null, "beat", "bar", "off" })
        {
            await Step(rig, bus, reference, referenceBus, "set both", new { start = S(1500), end = S(2500), snap }, new PlayerLoop(S(1500), S(2500), true));
            await Step(rig, bus, reference, referenceBus, "start alone", new { start = S(1000), snap }, new PlayerLoop(S(1000), S(2500), true)); // the end of the loop before is kept
            await Step(rig, bus, reference, referenceBus, "end alone", new { end = S(30_000), snap }, new PlayerLoop(S(1000), S(30_000), true));
            await Step(rig, bus, reference, referenceBus, "swapped", new { start = S(30_000), end = S(1000), snap }, new PlayerLoop(S(1000), S(30_000), true));
            await Step(rig, bus, reference, referenceBus, "end before start", new { end = S(500), snap }, new PlayerLoop(S(0), S(500), true));
            await Step(rig, bus, reference, referenceBus, "past the end", new { start = S(390_000), end = S(Length + 50_000), snap }, new PlayerLoop(S(390_000), S(Length), true));
            Assert.Equal(await referenceBus.Fail("loop.set", new { start = S(100), end = S(105), snap }), await bus.Fail("loop.set", new { start = S(100), end = S(105), snap }));
        }
        Assert.Contains("at least", await bus.Fail("loop.set", new { start = S(100), end = S(105) }));

        // loop.bars, shift and scale have no grid to work on and say so, or move by seconds as before.
        Assert.Contains("Tap the tempo", await bus.Fail("loop.bars", new { count = 4 }));
        await bus.Loop("loop.set", new { start = S(10_000), end = S(20_000) });
        Assert.Equal(new PlayerLoop(S(20_000), S(30_000), true), await bus.Loop("loop.shift", new { direction = "forward" }));
        Assert.Equal(new PlayerLoop(S(20_000), S(25_000), true), await bus.Loop("loop.scale", new { change = "half" }));
        Assert.Equal(new PlayerLoop(S(20_000), S(30_000), true), await bus.Loop("loop.scale", new { change = "double" }));
    }

    private static async Task Step(PlayerRig rig, PlayerBus bus, PlayerRig reference, PlayerBus referenceBus, string what, object args, PlayerLoop expected)
    {
        var got = await bus.Loop("loop.set", args);
        var plain = await referenceBus.Loop("loop.set", args);
        Assert.True(expected == got, $"{what}: expected {expected}, got {got}");
        Assert.True(plain == got, $"{what}: 2.0.1 gave {plain}, this gave {got}");
        Assert.Equal(reference.Now.Loop, rig.Now.Loop);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task With_no_trusted_grid_an_end_set_just_behind_the_playhead_still_closes_the_loop_there(bool lowConfidenceGrid)
    {
        // PlayerLoopTests.Setting_the_end_just_behind_the_playhead_closes_the_loop_there_and_goes_back_to_the_start, by command.
        var (rig, bus) = await OpenAsync(204, lowConfidenceGrid ? Steady(confidence: 0.2) : null);
        using var _rig = rig;
        await bus.Loop("loop.set", new { start = S(500) });
        await bus.Run("play");
        rig.Tick(1200);

        await bus.Loop("loop.set", new { end = S(1190) }); // the key press for "end here" arrives a moment after the playhead moved on
        Assert.Equal(new PlayerLoop(S(500), S(1190), true), rig.Now.Loop);
        Assert.Equal(500, rig.Now.PositionSamples);
        rig.Tick(690);
        Assert.Equal(500, rig.Now.PositionSamples);
    }

    // ------------------------------------------------------------------------------------------------ loop.bars

    [Fact]
    public async Task Four_bars_on_a_tempo_ramp_span_sixteen_detected_beats_not_sixteen_average_periods()
    {
        const long length = 1_500_000;
        var grid = TestGrids.Ramp(Phase, 30_000, 15_000, length);
        Assert.True(grid.Beats.Count > 40);
        var (rig, bus) = await OpenAsync(205, grid, length);
        using var _rig = rig;
        long Beat(int k) => (long)Math.Round(grid.Beats[k]) - Lead;
        double meanPeriod = (grid.Beats[^1] - grid.Beats[0]) / (grid.Beats.Count - 1);

        // From the playhead, a little after beat 6; the snap setting is beat, so the loop starts on that beat.
        await bus.Run("seek", new { seconds = S((long)grid.Beats[6] + 300) });
        var loop = await bus.Loop("loop.bars", new { count = 4 });
        Assert.Equal(new PlayerLoop(S(Beat(6)), S(Beat(22)), true, LoopSnap.Beat, 4), loop);
        double span = (loop!.End - loop.Start) * Sr;
        Assert.Equal(grid.Beats[22] - grid.Beats[6], span, 1);
        Assert.True(Math.Abs(span - 16 * meanPeriod) > 10_000, $"the span {span} is 16 average periods ({16 * meanPeriod}): the real beats were not used");
        Assert.True(Math.Abs(span - 16 * (grid.Beats[7] - grid.Beats[6])) > 10_000, "nor 16 periods of the local tempo");

        // From a time given by --from, the bar start at or before it (snap set to bar), 2 bars.
        rig.Settings.LoopSnap = LoopSnap.Bar;
        loop = await bus.Loop("loop.bars", new { count = 2, from = S((long)grid.Beats[13] + 10) }); // beat 13 is in the bar that starts at beat 12
        Assert.Equal(new PlayerLoop(S(Beat(12)), S(Beat(20)), true, LoopSnap.Bar, 2), loop);
        Assert.Equal(grid.Beats[20] - grid.Beats[12], (loop!.End - loop.Start) * Sr, 1);
    }

    [Fact]
    public async Task Bars_asked_for_past_what_the_grid_has_are_refused_with_a_sentence_and_what_fits_works()
    {
        // 19 beats (0 to 18), so bars start at beats 0, 4, 8, 12 and 16.
        var (rig, bus) = await OpenAsync(206, Steady());
        using var _rig = rig;
        long grace = 300;

        // From beat 12 under the beat setting: one bar of beats ends on beat 16, two on beat 20, which the song has not.
        await bus.Run("seek", new { seconds = S(Phase + 12 * T + grace) });
        var loop = await bus.Loop("loop.bars", new { count = 1 });
        Assert.Equal(new PlayerLoop(S(Edge(12)), S(Edge(16)), true, LoopSnap.Bar, 1), loop); // beats 12 and 16 are bar starts
        string refused = await bus.Fail("loop.bars", new { count = 2 });
        Assert.Equal("There are not 2 bars of beats after here yet.", refused);
        Assert.Equal(loop, rig.Now.Loop); // the loop from before stays

        // Under the bar setting the same: the last bar start is beat 16, so from beat 12 one bar fits and two do not.
        rig.Settings.LoopSnap = LoopSnap.Bar;
        Assert.Equal(new PlayerLoop(S(Edge(12)), S(Edge(16)), true, LoopSnap.Bar, 1), await bus.Loop("loop.bars", new { count = 1 }));
        Assert.Equal("There are not 2 bars of beats after here yet.", await bus.Fail("loop.bars", new { count = 2 }));

        // Where not even one bar fits (the last bar has no bar after it), it refuses the same way.
        Assert.Equal("There are not 1 bars of beats after here yet.", await bus.Fail("loop.bars", new { count = 1, from = S(Phase + 17 * T) }));
        await bus.Run("seek", new { seconds = S(Length - 100) });
        Assert.Equal(CoreText.Get("Player.LoopBarsNoGrid"), await bus.Fail("loop.bars", new { count = 1 })); // past the last beat the grid is no longer steady

        // The count itself is checked first.
        Assert.Equal("A loop can be 1 to 64 bars long.", await bus.Fail("loop.bars", new { count = 0 }));
        Assert.Equal("A loop can be 1 to 64 bars long.", await bus.Fail("loop.bars", new { count = 65 }));
        Assert.NotEmpty(await bus.Fail("loop.bars", new { }));
    }

    // ------------------------------------------------------------------------------------- loop.shift, loop.scale

    [Fact]
    public async Task Shift_stays_on_the_grid_and_clamps_at_both_ends_of_the_track_keeping_the_length()
    {
        var (rig, bus) = await OpenAsync(207, Steady());
        using var _rig = rig;

        // A loop of one bar moves a bar at a time, on bar starts.
        await bus.Loop("loop.set", new { start = S(Phase + 4 * T), end = S(Phase + 8 * T), snap = "bar" });
        Assert.Equal(new PlayerLoop(S(Edge(8)), S(Edge(12)), true, LoopSnap.Bar, 1), await bus.Loop("loop.shift", new { direction = "forward" }));
        Assert.Equal(new PlayerLoop(S(Edge(4)), S(Edge(8)), true, LoopSnap.Bar, 1), await bus.Loop("loop.shift", new { direction = "back" }));
        // A loop of three beats moves three beats, on beats.
        await bus.Loop("loop.set", new { start = S(Phase + 2 * T), end = S(Phase + 5 * T), snap = "beat" });
        Assert.Equal(new PlayerLoop(S(Edge(5)), S(Edge(8)), true, LoopSnap.Beat, null), await bus.Loop("loop.shift", new { direction = "forward" }));

        // At the front: there is no bar before the first, so it moves by its length and stops at the start of the track.
        await bus.Loop("loop.set", new { start = S(Phase), end = S(Phase + 4 * T), snap = "bar" });
        long length = (long)Math.Round((rig.Now.Loop!.End - rig.Now.Loop.Start) * Sr);
        var loop = await bus.Loop("loop.shift", new { direction = "back" });
        Assert.Equal(0, loop!.Start);
        Assert.Equal(length, (long)Math.Round((loop.End - loop.Start) * Sr));
        Assert.Equal(loop, await bus.Loop("loop.shift", new { direction = "back" })); // and stays there

        // At the back: forward shifts walk to the end of the track and stop with the end on it.
        PlayerLoop? last = null;
        for (int i = 0; i < 8; i++)
        {
            loop = await bus.Loop("loop.shift", new { direction = "forward" });
            Assert.True(loop!.End <= S(Length));
            Assert.Equal(length, (long)Math.Round((loop.End - loop.Start) * Sr)); // never shorter
            Assert.True(last is null || loop.Start >= last.Start);
            last = loop;
        }
        Assert.Equal(S(Length), loop!.End);

        Assert.Contains("forward", await bus.Fail("loop.shift", new { direction = "sideways" }));
        await bus.Run("loop.clear");
        Assert.Equal("There is no loop yet. Set one first.", await bus.Fail("loop.shift", new { direction = "forward" }));
    }

    [Fact]
    public async Task Scale_stays_on_the_grid_clamps_at_the_end_and_respects_the_minimum_length()
    {
        var (rig, bus) = await OpenAsync(208, Steady(), minLoopSeconds: 0.3);
        using var _rig = rig;

        await bus.Loop("loop.set", new { start = S(Phase), end = S(Phase + 4 * T), snap = "bar" });
        Assert.Equal(new PlayerLoop(S(Edge(0)), S(Edge(8)), true, LoopSnap.Bar, 2), await bus.Loop("loop.scale", new { change = "double" }));
        Assert.Equal(new PlayerLoop(S(Edge(0)), S(Edge(16)), true, LoopSnap.Bar, 4), await bus.Loop("loop.scale", new { change = "double" }));
        Assert.Equal(new PlayerLoop(S(Edge(0)), S(Edge(8)), true, LoopSnap.Bar, 2), await bus.Loop("loop.scale", new { change = "half" }));
        Assert.Equal(new PlayerLoop(S(Edge(0)), S(Edge(4)), true, LoopSnap.Bar, 1), await bus.Loop("loop.scale", new { change = "half" }));
        Assert.Equal(new PlayerLoop(S(Edge(0)), S(Edge(2)), true, LoopSnap.Beat, null), await bus.Loop("loop.scale", new { change = "half" })); // half a bar is two beats

        // Four bars is all the song has: doubling again runs out of grid and ends at the end of the track.
        await bus.Loop("loop.set", new { start = S(Phase), end = S(Phase + 16 * T), snap = "bar" });
        var doubled = await bus.Loop("loop.scale", new { change = "double" });
        Assert.Equal(S(Edge(0)), doubled!.Start);
        Assert.Equal(S(Length), doubled.End);
        Assert.Equal(LoopSnap.Off, doubled.Snap); // that end is not on a beat

        // One beat is 0.5 s; half of it is under the 0.3 s minimum, so it is refused and the loop stays.
        var oneBeat = await bus.Loop("loop.set", new { start = S(Phase + 2 * T), end = S(Phase + 3 * T), snap = "beat" });
        Assert.Equal(new PlayerLoop(S(Edge(2)), S(Edge(3)), true, LoopSnap.Beat, null), oneBeat);
        string refused = await bus.Fail("loop.scale", new { change = "half" });
        Assert.Equal("A loop must be at least 0.3 seconds long.", refused);
        Assert.Equal(oneBeat, rig.Now.Loop);
        Assert.Equal(new PlayerLoop(S(Edge(2)), S(Edge(4)), true, LoopSnap.Beat, null), await bus.Loop("loop.scale", new { change = "double" })); // doubling still works

        Assert.Contains("double", await bus.Fail("loop.scale", new { change = "triple" }));
    }

    // -------------------------------------------------------------------------- the end that closes the loop, or is reached

    /// <summary>60 bpm (a beat is a second, so a snapped end can sit well beyond the 0.3 s grace), nine beats from 1000.</summary>
    private static async Task<(PlayerRig Rig, PlayerBus Bus)> SlowGridAsync(int seed) =>
        await OpenAsync(seed, TestGrids.Steady(Phase, Sr, 9L * Sr + Phase + 10));

    private static long Beat60(int k) => Phase + k * Sr - Lead;

    private static async Task PlayToAsync(PlayerRig rig, PlayerBus bus, long position)
    {
        await bus.Run("play");
        while (rig.Now.PositionSamples < position) rig.Tick(Math.Min(4000, position - rig.Now.PositionSamples));
        Assert.Equal(position, rig.Now.PositionSamples);
    }

    [Fact]
    public async Task An_end_snapped_behind_the_playhead_closes_the_loop_and_one_snapped_ahead_is_played_on_to_and_wraps()
    {
        var (rig, bus) = await SlowGridAsync(209);
        using var _rig = rig;
        await bus.Loop("loop.set", new { start = S(Beat60(1) + 3000) });
        Assert.Equal(S(Beat60(1)), rig.Now.Loop!.Start);

        // 0.45 s after beat 3: the end snaps back to beat 3, further behind the playhead than the 0.3 s grace.
        long pos = Phase + 3 * Sr + 19_845;
        await PlayToAsync(rig, bus, pos);
        var loop = await bus.Loop("loop.set", new { end = S(pos - 10) });
        Assert.Equal(S(Beat60(3)), loop!.End);
        Assert.True(pos - Beat60(3) > LoopMath.CloseGraceSeconds * Sr);
        Assert.Equal(Beat60(1), rig.Now.PositionSamples); // it closed: back at the start
        rig.Tick(500);
        Assert.Equal(Beat60(1) + 500, rig.Now.PositionSamples);

        // 0.55 s after beat 3: the nearest beat is the next, ahead. Playback runs on to it and wraps there.
        await bus.Run("pause");
        await bus.Loop("loop.set", new { start = S(Beat60(1)), end = S(Length - 1) });
        pos = Phase + 3 * Sr + 24_255;
        await bus.Run("seek", new { seconds = S(pos) });
        await PlayToAsync(rig, bus, pos);
        loop = await bus.Loop("loop.set", new { end = S(pos - 10) });
        Assert.Equal(S(Beat60(4)), loop!.End);
        Assert.Equal(pos, rig.Now.PositionSamples); // not closed: it plays on
        long left = Beat60(4) - pos;
        rig.Tick(left - 1);
        Assert.Equal(Beat60(4) - 1, rig.Now.PositionSamples);
        rig.Tick(101);
        Assert.Equal(Beat60(1) + 100, rig.Now.PositionSamples); // and wraps at the snapped end
    }
}
