#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Handlers;
using StemSplitter.Core.Library;
using StemSplitter.Core.Player;
using StemSplitter.Core.Tempo;

namespace StemSplitter.Core.Tests.Tempo;

/// <summary>A detector the test drives: it remembers each track's callback, and the test hands it grids.</summary>
internal sealed class FakeTempoDetector : ITempoDetector
{
    public readonly List<(TrackInfo Track, Action<BeatGrid> OnGrid, Session Session)> Opened = [];

    public ITempoSession Open(TrackInfo track, Action<BeatGrid> onGrid)
    {
        var session = new Session();
        Opened.Add((track, onGrid, session));
        return session;
    }

    /// <summary>Reports <paramref name="grid"/> for the latest track, as the detector's thread would.</summary>
    public void Publish(BeatGrid grid) => Opened[^1].OnGrid(grid);

    internal sealed class Session : ITempoSession
    {
        public int Reports;
        public bool Disposed;
        public void ChunksReady(IReadOnlyList<bool> ready) => Reports++;
        public bool WaitIdle(TimeSpan timeout) => true;
        public void Dispose() => Disposed = true;
    }
}

/// <summary>The player's count-in on a detected grid: clicks on the song's beats, the pre-roll, and tapped overrides.</summary>
public class TempoPlayerTests
{
    private const int Sr = PlayerRig.SampleRate;
    private const long T = 22050; // a beat at 120 bpm

    private static BeatGrid Grid(double phase, double confidence = 1, long length = 400_000)
    {
        var beats = new List<double>();
        for (double b = phase; b < length; b += T) beats.Add(b);
        return new BeatGrid(120, confidence, beats, beats.Select(_ => confidence).ToArray(), Sr);
    }

    [Fact]
    public async Task On_a_detected_grid_the_clicks_are_the_songs_beats_and_the_music_comes_in_on_time()
    {
        var tempo = new FakeTempoDetector();
        using var rig = new PlayerRig(tempo: tempo);
        var (_, seed) = await rig.LoadAsync(80, 300_000);
        rig.Jobs.WaitIdle();
        Assert.True(tempo.Opened[^1].Session.Reports > 0); // the detector hears about separated chunks
        tempo.Publish(Grid(1000));
        Assert.Equal(new PlayerCountIn(false, 4, 120, true, 0, TempoSource.Detected, 120, 1), rig.Now.CountIn);

        rig.Player.SetCountIn(true, 2, null, null);
        rig.Player.Play();
        // The song's first beat is 1000 samples in: the music starts 1000 samples before the click after the last one.
        long lead = 2 * T - 1000;
        rig.Tick(T - 4);
        Assert.Equal(1, rig.Now.CountIn!.Beat);
        rig.Tick(8);
        Assert.Equal(2, rig.Now.CountIn!.Beat);
        rig.Tick(lead - T - 8);
        Assert.Equal(0, rig.Now.PositionSamples);
        rig.Tick(4 + 2000);
        Assert.Equal(0, rig.Now.CountIn!.Beat);
        Assert.Equal(2000, rig.Now.PositionSamples);

        var tap = rig.ReadTap();
        for (long f = 0; f < lead; f++)
        {
            float click = CountInMath.Click(f, T, Sr) * StemPlayer.ClickGain;
            Assert.True(Math.Abs(tap[f * 2] - click) < 1e-6, $"click frame {f}");
        }
        PlayerRig.AssertAudio(PlayerRig.Expected(seed, 0, 2000), tap[(int)(lead * 2)..(int)((lead + 2000) * 2)], "the music after the clicks");
    }

    [Fact]
    public async Task Without_a_steady_beat_play_starts_two_seconds_early_with_no_clicks()
    {
        var tempo = new FakeTempoDetector();
        using var rig = new PlayerRig(tempo: tempo);
        var (_, seed) = await rig.LoadAsync(81, 300_000);
        rig.Jobs.WaitIdle();
        tempo.Publish(Grid(0, confidence: 0.2));
        Assert.Equal(TempoSource.None, rig.Now.CountIn!.Source);
        Assert.Equal(120, rig.Now.CountIn!.DetectedBpm);

        rig.Player.SetCountIn(true, 4, null, null);
        rig.Player.Seek(200_000.0 / Sr);
        rig.Player.Play();
        long start = 200_000 - 2 * Sr;
        Assert.Equal(start, rig.Now.PositionSamples);
        rig.Tick(1500);
        Assert.Equal(0, rig.Now.CountIn!.Beat);
        Assert.Equal(start + 1500, rig.Now.PositionSamples);
        PlayerRig.AssertAudio(PlayerRig.Expected(seed, start, 1500), rig.ReadTap(), "music from the first frame, no clicks");
    }

    [Fact]
    public async Task A_tapped_tempo_overrides_the_detected_one_until_it_is_cleared()
    {
        var tempo = new FakeTempoDetector();
        using var rig = new PlayerRig(tempo: tempo);
        var (track, _) = await rig.LoadAsync(82, 100_000);
        tempo.Publish(Grid(0));
        rig.Player.SetCountIn(null, null, 100, null);
        Assert.Equal(TempoSource.Tapped, rig.Now.CountIn!.Source);
        Assert.Equal(100, rig.Now.CountIn!.Bpm);
        Assert.Equal(120, rig.Now.CountIn!.DetectedBpm);

        rig.Player.ClearTempo();
        Assert.Equal(TempoSource.Detected, rig.Now.CountIn!.Source);
        Assert.Equal(120, rig.Now.CountIn!.Bpm);
        Assert.Null(rig.Settings.TrackTempo(track.Id));
    }

    [Fact]
    public void Clearing_the_tempo_needs_a_track()
    {
        using var rig = new PlayerRig();
        Assert.Throws<PlayerRefusedException>(rig.Player.ClearTempo);
    }

    [Fact]
    public async Task A_grid_reported_for_a_track_that_was_closed_is_ignored()
    {
        var tempo = new FakeTempoDetector();
        using var rig = new PlayerRig(tempo: tempo);
        await rig.LoadAsync(83, 50_000);
        var first = tempo.Opened[^1];
        await rig.LoadAsync(84, 50_000);
        Assert.True(first.Session.Disposed);
        first.OnGrid(Grid(0));
        Assert.Equal(TempoSource.None, rig.Now.CountIn!.Source);
        Assert.Null(rig.Player.DetectedGrid);
    }

    [Fact]
    public async Task Taps_at_half_speed_set_the_songs_own_tempo()
    {
        using var rig = new PlayerRig();
        await rig.LoadAsync(85, 50_000);
        rig.Jobs.WaitIdle();
        rig.Player.SetSpeed(0.5);
        var handler = new TempoTapHandler(new Lazy<IPlayer>(() => rig.Player), new TapTempo(), rig.Clock);
        var none = System.Text.Json.JsonSerializer.SerializeToElement(new { });
        for (int i = 0; i < 4; i++)
        {
            await handler.HandleAsync(none, new CommandContext(null, CancellationToken.None));
            rig.Clock.Advance(TimeSpan.FromMilliseconds(500)); // 120 bpm as heard
        }
        Assert.Equal(240, rig.Now.CountIn!.Bpm);
        Assert.Equal(TempoSource.Tapped, rig.Now.CountIn!.Source);
    }
}

/// <summary>The real detector over a library track whose drums are written chunk by chunk.</summary>
public class TempoDetectorTests
{
    private const int Sr = SyntheticDrums.Sr;

    private static (StemLibrary Library, TrackInfo Info, float[] Drums) Track(TempDir dir, string[] sources, int seconds = 24, int chunkSeconds = 6)
    {
        var library = new StemLibrary(dir.Combine("library"));
        var source = LibraryKit.WriteSource(dir.Path, "song.bin", string.Join(",", sources));
        var info = library.CreateTrack(new NewTrack("t" + sources.Length, "Song", "htdemucs", sources, seconds * Sr, source, chunkSeconds * Sr));
        var drums = SyntheticDrums.Render(SyntheticDrums.Steady(120, seconds), seconds, jitterMs: 4);
        return (library, info, drums);
    }

    private static void Write(StemLibrary library, TrackInfo info, float[] drums, int chunk) =>
        Write(library, info, new Dictionary<string, float[]> { ["drums"] = drums }, chunk);

    /// <summary>Writes chunk <paramref name="chunk"/> with each named stem's audio on both channels (silence for the rest).</summary>
    private static void Write(StemLibrary library, TrackInfo info, IReadOnlyDictionary<string, float[]> stems, int chunk)
    {
        var (start, end) = library.ChunkBounds(info.Id, chunk);
        int n = (int)(end - start);
        var planar = new float[info.Sources.Count * 2 * n];
        foreach (var (name, audio) in stems)
        {
            int d = info.Sources.ToList().IndexOf(name);
            if (d >= 0)
                for (int c = 0; c < 2; c++)
                    Array.Copy(audio, start, planar, (d * 2 + c) * n, n);
        }
        library.WriteChunk(info.Id, chunk, planar);
    }

    [Fact]
    public void The_grid_appears_after_the_first_chunk_and_holds_as_the_rest_arrive()
    {
        using var dir = new TempDir();
        var (library, info, drums) = Track(dir, ["drums", "bass", "other", "vocals"]);
        using var lib = library;
        var grids = new List<BeatGrid>();
        using var session = new TempoDetector(library).Open(info, g => { lock (grids) grids.Add(g); });

        var ready = new bool[info.NumChunks];
        Write(library, info, drums, 0);
        ready[0] = true;
        session.ChunksReady(ready);
        Assert.True(session.WaitIdle(TimeSpan.FromSeconds(10)));
        BeatGrid first;
        lock (grids) first = grids[^1];
        Assert.InRange(first.Bpm, 118.8, 121.2);
        Assert.True(first.IsUsable);

        for (int c = 1; c < info.NumChunks; c++)
        {
            Write(library, info, drums, c);
            ready[c] = true;
        }
        session.ChunksReady(ready);
        Assert.True(session.WaitIdle(TimeSpan.FromSeconds(10)));
        BeatGrid last;
        lock (grids) last = grids[^1];
        Assert.InRange(last.Bpm, 119.4, 120.6);
        Assert.True(last.Beats[^1] > 20 * Sr, "beats run to the end of the track");
        Assert.True(last.TryBeatNear(15 * Sr, 0, out double beat, out _, out _));
        double truth = SyntheticDrums.Steady(120, 24).Select(t => t * Sr).MinBy(t => Math.Abs(t - beat));
        Assert.InRange(Math.Abs(beat - truth), 0, 0.02 * Sr);
    }

    [Fact]
    public void A_track_without_a_drums_stem_and_nothing_else_to_follow_gets_no_grid()
    {
        using var dir = new TempDir();
        var (library, info, drums) = Track(dir, ["vocals", "other"], seconds: 12);
        using var lib = library;
        int calls = 0;
        using var session = new TempoDetector(library).Open(info, _ => Interlocked.Increment(ref calls));
        for (int c = 0; c < info.NumChunks; c++) Write(library, info, drums, c);
        session.ChunksReady(Enumerable.Repeat(true, info.NumChunks).ToArray());
        Assert.True(session.WaitIdle(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, calls);
    }

    [Fact]
    public void A_track_without_a_drums_stem_follows_its_bass_and_other_stems()
    {
        using var dir = new TempDir();
        var (library, info, _) = Track(dir, ["bass", "other", "vocals"]);
        using var lib = library;
        var beats = SyntheticDrums.Steady(120, 24);
        var stems = new Dictionary<string, float[]>
        {
            ["bass"] = SyntheticDrums.Bass(beats, 24),
            ["other"] = SyntheticDrums.Chords(beats, 24),
            ["vocals"] = SyntheticDrums.Render(SyntheticDrums.Steady(97, 24), 24), // left out of the mix: another tempo
        };
        var grids = new List<BeatGrid>();
        using var session = new TempoDetector(library).Open(info, g => { lock (grids) grids.Add(g); });
        for (int c = 0; c < info.NumChunks; c++) Write(library, info, stems, c);
        session.ChunksReady(Enumerable.Repeat(true, info.NumChunks).ToArray());
        Assert.True(session.WaitIdle(TimeSpan.FromSeconds(10)));
        BeatGrid last;
        lock (grids) last = grids[^1];
        Assert.Equal(BeatSource.Mix, last.Source);
        Assert.InRange(last.Bpm, 118.8, 121.2);
        Assert.True(last.IsUsable, $"confidence {last.Confidence}");
    }

    [Fact]
    public void Drums_that_stop_for_a_break_are_carried_through_it_by_the_mix_as_the_chunks_arrive()
    {
        using var dir = new TempDir();
        var (library, info, _) = Track(dir, ["drums", "bass", "other", "vocals"], seconds: 48);
        using var lib = library;
        var beats = SyntheticDrums.Steady(120, 48);
        var stems = new Dictionary<string, float[]>
        {
            ["drums"] = SyntheticDrums.Silence(SyntheticDrums.Render(beats, 48, jitterMs: 4), 18, 34),
            ["bass"] = SyntheticDrums.Bass(beats, 48),
            ["other"] = SyntheticDrums.Chords(beats, 48),
        };
        var grids = new List<BeatGrid>();
        using var session = new TempoDetector(library).Open(info, g => { lock (grids) grids.Add(g); });
        var ready = new bool[info.NumChunks];
        for (int c = 0; c < info.NumChunks; c++)
        {
            Write(library, info, stems, c);
            ready[c] = true;
            session.ChunksReady(ready);
            Assert.True(session.WaitIdle(TimeSpan.FromSeconds(10)));
        }
        BeatGrid last;
        lock (grids) last = grids[^1];
        Assert.Equal(BeatSource.Drums, last.Source);
        Assert.True(last.TryBeatNear(26 * Sr, 0, out double beat, out _, out double sure));
        Assert.True(sure >= BeatGrid.Usable, $"the middle of the break: confidence {sure}");
        Assert.InRange(Math.Abs(beat - beats.Select(t => t * Sr).MinBy(t => Math.Abs(t - beat))), 0, 0.025 * Sr);
    }

    [Fact]
    public void After_dispose_no_grid_is_reported()
    {
        using var dir = new TempDir();
        var (library, info, drums) = Track(dir, ["drums", "bass"], seconds: 12);
        using var lib = library;
        int calls = 0;
        var session = new TempoDetector(library).Open(info, _ => Interlocked.Increment(ref calls));
        session.Dispose();
        for (int c = 0; c < info.NumChunks; c++) Write(library, info, drums, c);
        session.ChunksReady(Enumerable.Repeat(true, info.NumChunks).ToArray());
        Assert.True(session.WaitIdle(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, calls);
    }
}
