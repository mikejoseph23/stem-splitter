using StemSplitter.Core.Player;
using Ui = StemSplitter.ViewModels.State;

namespace StemSplitter.Core.Tests;

/// <summary>
/// The core's player snapshot is what M14 maps onto <c>StemSplitter.ViewModels.State.PlayerSnapshot</c>. Core and Hosting
/// cannot reference the view models, so this test (which can see both) keeps the two shapes from drifting apart: same
/// members under the same names, same enum values, so the mapping stays one line per field.
/// </summary>
public class SnapshotShapeTests
{
    private static string[] Props(Type type) =>
        type.GetProperties().Where(p => p.GetMethod?.IsStatic == false && p.Name != "EqualityContract" && p.GetCustomAttributes(typeof(System.Text.Json.Serialization.JsonIgnoreAttribute), false).Length == 0)
            .Select(p => p.Name).Order().ToArray();

    private static string[] Names(Type enumType) => Enum.GetNames(enumType).Order().ToArray();

    [Fact]
    public void Enums_have_the_same_values()
    {
        Assert.Equal(Names(typeof(Ui.PlayerStatus)), Names(typeof(PlayerStatus)));
        Assert.Equal(Names(typeof(Ui.PlayerMode)), Names(typeof(PlayerMode)));
        Assert.Equal(Names(typeof(Ui.HardwareTier)), Names(typeof(Core.Hardware.HardwareTier)));
        Assert.Equal(Names(typeof(Ui.LiveNoticeKind)), Names(typeof(Platform.CaptureEventKind)));
        Assert.Equal(Names(typeof(Ui.TempoSource)), Names(typeof(TempoSource)));
        Assert.Equal(Names(typeof(Ui.TempoOrigin)), Names(typeof(TempoOrigin)));
        Assert.Equal(Names(typeof(Ui.LoopSnap)), Names(typeof(LoopSnap)));
        Assert.Equal(Names(typeof(Ui.TempoFactor)), Names(typeof(TempoFactor)));
    }

    [Fact]
    public void The_snapshot_has_every_field_the_view_models_read()
    {
        var ui = Props(typeof(Ui.PlayerSnapshot));
        var core = Props(typeof(PlayerSnapshot));
        Assert.Empty(ui.Except(core));                       // nothing the UI reads is missing
        Assert.Equal(new[] { "PositionSamples", "Underruns" }, core.Except(ui)); // the core adds the exact sample position and the dropout count (the UI shows neither)
    }

    [Fact]
    public void The_small_records_match_field_for_field()
    {
        Assert.Equal(Props(typeof(Ui.StemSnapshot)), Props(typeof(PlayerStem)));
        Assert.Equal(Props(typeof(Ui.LiveSnapshot)), Props(typeof(PlayerLive)));
        Assert.Equal(Props(typeof(Ui.MonitorSnapshot)), Props(typeof(PlayerMonitor)));
        Assert.Equal(Props(typeof(Ui.RecordingSnapshot)), Props(typeof(PlayerRecording)));
        Assert.Equal(Props(typeof(Ui.LoopSnapshot)), Props(typeof(PlayerLoop)));
        Assert.Equal(Props(typeof(Ui.CountInSnapshot)), Props(typeof(PlayerCountIn)));
        Assert.Equal(Props(typeof(Ui.TempoSnapshot)), Props(typeof(PlayerTempo)));
        Assert.Equal(Props(typeof(Ui.TrainerSnapshot)), Props(typeof(PlayerTrainer)));
    }

    [Fact]
    public void The_track_has_what_the_ui_track_has_under_the_ui_names()
    {
        // The UI's TrackInfo is the web contract's (kind as a string, last-used as LastUsed); the core's carries the same facts.
        var ui = Props(typeof(Ui.TrackInfo)).Select(n => n == "LastUsed" ? "Used" : n).Order().ToArray();
        var core = Props(typeof(PlayerTrack));
        // Kept, Shared, OwnWork and Bytes are only in what library.list returns (TrackWire), not in the player's track.
        Assert.Empty(ui.Except(core).Except(["Kept", "Shared", "OwnWork", "Bytes"]));
        Assert.Empty(ui.Except(Props(typeof(StemSplitter.Core.Commands.Shapes.TrackWire))));
    }
}
