using System.Text.Json.Nodes;
using StemSplitter.Core.Settings;
using StemSplitter.Core.Tempo;
using StemSplitter.Core.Tests.Models;

namespace StemSplitter.Core.Tests;

/// <summary><c>tempo.tracks</c> in the settings file: round trip, 2.0's <c>countIn.tempos</c>, migration and pruning.</summary>
public class TrackTempoSettingsTests : IDisposable
{
    private readonly ModelTestPaths _paths = new();

    public void Dispose() => _paths.Dispose();

    private SettingsStore Store() => new(_paths, new SettingsStoreOptions { FlushDelay = TimeSpan.Zero });

    private JsonObject OnDisk() => (JsonObject)JsonNode.Parse(File.ReadAllText(_paths.SettingsFile))!;

    private void Write(string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_paths.SettingsFile)!);
        File.WriteAllText(_paths.SettingsFile, json);
    }

    [Fact]
    public void A_correction_round_trips_and_leaves_out_its_defaults()
    {
        var tempo = new TrackTempo(62, 0.36, 0.5, 20, 3.41, 3);
        using (var store = Store()) store.SetTrackTempo("a", tempo);
        using (var store = Store()) Assert.Equal(tempo, store.TrackTempoOf("a"));

        using (var store = Store()) store.SetTrackTempo("b", new TrackTempo(NudgeMs: -10));
        var b = (JsonObject)OnDisk()["tempo"]!["tracks"]!["b"]!;
        Assert.Equal(new[] { "nudgeMs" }, b.Select(p => p.Key));
        using (var store = Store()) Assert.Equal(TrackTempo.None, store.TrackTempoOf("missing"));
    }

    [Fact]
    public void A_tempo_saved_by_2_0_reads_as_a_tempo_without_an_anchor_and_moves_over_when_written()
    {
        Write("""{"countIn": {"tempos": {"old": 96.5, "other": 120}}}""");
        using (var store = Store())
        {
            Assert.Equal(new TrackTempo(Bpm: 96.5), store.TrackTempoOf("old"));
            Assert.Equal(96.5, store.TrackTempo("old"));
            store.SetTrackTempo("old", store.TrackTempoOf("old") with { Factor = 2 });
        }
        var disk = OnDisk();
        Assert.False(((JsonObject)disk["countIn"]!["tempos"]!).ContainsKey("old"));
        Assert.Equal(120, disk["countIn"]!["tempos"]!["other"]!.GetValue<double>()); // the others stay until written
        using (var store = Store()) Assert.Equal(new TrackTempo(Bpm: 96.5, Factor: 2), store.TrackTempoOf("old"));
    }

    [Fact]
    public void Keys_a_newer_version_wrote_in_an_entry_are_kept_and_clearing_removes_only_the_correction()
    {
        Write("""{"tempo": {"tracks": {"a": {"bpm": 90, "loop": {"start": 1, "end": 2}}}}}""");
        using (var store = Store())
        {
            store.SetTrackTempo("a", new TrackTempo(Bpm: 91, AnchorSeconds: 0.5));
            Assert.NotNull(OnDisk()["tempo"]!["tracks"]!["a"]!["loop"]);
            store.RemoveTrackTempo("a");
        }
        var a = (JsonObject)OnDisk()["tempo"]!["tracks"]!["a"]!;
        Assert.Equal(new[] { "loop" }, a.Select(p => p.Key));
    }

    [Fact]
    public void Out_of_range_values_read_as_their_defaults()
    {
        Write("""{"tempo": {"tracks": {"a": {"bpm": 900, "factor": 3, "beatsPerBar": 40, "nudgeMs": 5000, "anchorSeconds": -1}}}}""");
        using var store = Store();
        Assert.Equal(new TrackTempo(NudgeMs: TrackTempo.MaxNudgeMs), store.TrackTempoOf("a"));
    }

    [Fact]
    public void Prune_drops_entries_of_tracks_not_in_the_library_in_both_keys_and_forget_drops_the_whole_entry()
    {
        Write("""{"countIn": {"tempos": {"gone1": 100, "kept": 110}}, "tempo": {"tracks": {"gone2": {"bpm": 90}, "kept": {"bpm": 91, "loop": {}}}}}""");
        using var store = Store();
        Assert.Equal(new[] { "gone2", "kept", "gone1" }, store.TrackTempoIds());
        Assert.Equal(2, store.PruneTrackTempos(id => id == "kept"));
        Assert.Equal(new[] { "kept" }, store.TrackTempoIds());
        store.ForgetTrackTempo("kept");
        Assert.Empty(store.TrackTempoIds());
        Assert.Null(OnDisk()["tempo"]?["tracks"]);
    }
}
