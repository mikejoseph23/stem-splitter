#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text.Json;
using StemSplitter.App.State;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Library;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using Ui = StemSplitter.ViewModels.State;

namespace StemSplitter.App.Tests;

/// <summary>The head's two pieces of wiring: the adapter from the core's player state to the UI's, and the bus that waits for the host.</summary>
public class HeadWiringTests
{
    private sealed class StubPlayer : IPlayer
    {
        public PlayerSnapshot Current { get; set; } = PlayerSnapshot.Empty;
        public event Action<PlayerSnapshot>? Changed;
        public void Raise() => Changed?.Invoke(Current);
        public void ReadLevels(Span<float> stemPeaks, out float monitorPeak, out float masterPeak)
        {
            stemPeaks.Fill(0.5f);
            monitorPeak = 0.25f;
            masterPeak = 0.75f;
        }
        public Task<PlayerTrack?> LoadFileAsync(string path, string? title = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<PlayerTrack?> LoadTrackAsync(string trackId, CancellationToken ct = default) => throw new NotSupportedException();
        public void Play() { }
        public void Pause() { }
        public void Seek(double seconds) { }
        public void SetLoop(double? startSeconds, double? endSeconds, LoopSnap? snap = null) { }
        public void SetLoopBars(int count, double? fromSeconds = null) { }
        public void ShiftLoop(bool forward) { }
        public void ScaleLoop(bool doubled) { }
        public void SetTrainer(TrainerChange change) { }
        public void StopTrainer() { }
        public void SetLoopOn(bool on) { }
        public void ClearLoop() { }
        public void SetCountIn(bool? on, int? beats, double? bpm, bool? fromLoopStart) { }
        public void ClearTempo() { }
        public void SetTempo(TempoChange change) { }
        public PlayerTempoGrid ReadTempoGrid() => throw new PlayerRefusedException("no track");
        public void SetStemGain(string stem, double db) { }
        public void SetStemMute(string stem, bool on) { }
        public void SetStemSolo(string stem, bool on) { }
        public void SetMasterGain(double db) { }
        public void SetSoloOthers(double db) { }
        public void ResetMixer() { }
        public void SetSpeed(double speed) { }
        public void SetTranspose(int semitones) { }
        public void ClearMutesAndSolos() { }
        public void SetOutputDevice(string? deviceId) { }
    }

    private static PlayerTrack CoreTrack() => new("abc-htdemucs", "Artist - Song", "htdemucs", ["drums", "bass", "other", "vocals"], 44100, 441_000, 10,
        441_000, 1, [true], true, TrackKind.Capture, new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public void Before_a_player_is_attached_the_feed_is_the_empty_player_with_silent_meters()
    {
        var feed = new CorePlayerFeed();
        Assert.Equal(Ui.PlayerStatus.Empty, feed.Current.Status);
        var peaks = new float[4];
        feed.ReadLevels(peaks, out var monitor, out var master);
        Assert.All(peaks, p => Assert.Equal(0, p));
        Assert.Equal(0, master);
        Assert.Equal(0, monitor);
    }

    [Fact]
    public void The_core_snapshot_maps_field_for_field_and_the_track_keeps_its_identity_between_reads()
    {
        var player = new StubPlayer();
        var track = CoreTrack();
        player.Current = new PlayerSnapshot
        {
            Status = PlayerStatus.Buffering,
            Position = 12.5,
            Duration = 10,
            Track = track,
            ChunksReady = track.ChunksReady,
            Stems = [new PlayerStem("drums", -3, true, false), new PlayerStem("bass", 0, false, true)],
            MasterDb = -6,
            Tier = HardwareTier.Gpu,
            Monitor = new PlayerMonitor("Scarlett", true, 2),
            Recording = new PlayerRecording(true, "/m/take.wav", 4.5),
            Loop = new PlayerLoop(2, 4.5, true),
            CountIn = new PlayerCountIn(true, 4, 97.5, true, 2),
            Error = "careful",
        };
        var feed = new CorePlayerFeed();
        feed.Attach(player);

        var first = feed.Current;
        Assert.Equal(Ui.PlayerStatus.Buffering, first.Status);
        Assert.Equal(12.5, first.Position);
        Assert.Equal(Ui.HardwareTier.Gpu, first.Tier);
        Assert.Equal(-6, first.MasterDb);
        Assert.Equal(new Ui.StemSnapshot("drums", -3, true, false), first.Stems[0]);
        Assert.Equal(new Ui.MonitorSnapshot("Scarlett", true, 2), first.Monitor);
        Assert.Equal(new Ui.RecordingSnapshot(true, "/m/take.wav", 4.5), first.Recording);
        Assert.Equal("careful", first.Error);
        Assert.Equal(new Ui.LoopSnapshot(2, 4.5, true), first.Loop);
        Assert.Equal(new Ui.CountInSnapshot(true, 4, 97.5, true, 2), first.CountIn);
        Assert.Equal("Artist - Song", first.Track!.Title);
        Assert.Equal("capture", first.Track.Kind);
        Assert.True(first.Track.IsCapture);
        Assert.Equal(track.Used, first.Track.LastUsed);
        Assert.Equal(441_000, first.Track.NumSamples);

        // The view model decides whether anything but the position changed by comparing the track by reference.
        player.Current = player.Current with { Position = 13 };
        var second = feed.Current;
        Assert.Same(first.Track, second.Track);
        Assert.Same(first.Stems, second.Stems);
        Assert.Equal(13, second.Position);

        player.Current = player.Current with { Track = CoreTrack() };
        Assert.NotSame(first.Track, feed.Current.Track);
    }

    [Fact]
    public void The_tempo_block_the_loops_grid_fields_and_the_trainer_map_for_the_practice_surfaces()
    {
        var player = new StubPlayer
        {
            Current = new PlayerSnapshot
            {
                Status = PlayerStatus.Paused,
                Track = CoreTrack(),
                Loop = new PlayerLoop(1.995, 9.995, false, LoopSnap.Bar, 4),
                Tempo = new PlayerTempo(124.5, TempoSource.Tapped, TempoOrigin.Others, 0.71, 3, 0.5, -20, 7, TempoFactor.Half),
                Trainer = new PlayerTrainer(true, 70, 5, 2, 100, 1, 11, false),
            },
        };
        var feed = new CorePlayerFeed();
        feed.Attach(player);

        var s = feed.Current;
        Assert.Equal(new Ui.LoopSnapshot(1.995, 9.995, false, Ui.LoopSnap.Bar, 4), s.Loop);
        Assert.Equal(new Ui.TempoSnapshot(124.5, Ui.TempoSource.Tapped, Ui.TempoOrigin.Others, 0.71, 3, 0.5, -20, 7, Ui.TempoFactor.Half), s.Tempo);
        Assert.Equal(new Ui.TrainerSnapshot(true, 70, 5, 2, 100, 1, 11, false), s.Trainer);

        player.Current = player.Current with { Loop = new PlayerLoop(2, 3, true, LoopSnap.Beat), Tempo = null, Trainer = null };
        Assert.Equal(Ui.LoopSnap.Beat, feed.Current.Loop!.Snap);
        Assert.Null(feed.Current.Loop.Bars);
        Assert.Null(feed.Current.Tempo); // no track or live: no tempo block
        Assert.Null(feed.Current.Trainer);
    }

    [Fact]
    public void The_live_block_maps_every_field_including_the_capture_notice()
    {
        var player = new StubPlayer
        {
            Current = new PlayerSnapshot
            {
                Mode = PlayerMode.Live,
                Status = PlayerStatus.Playing,
                Live = new PlayerLive("Safari", 8.5, true, SecondsCaptured: 31.25, AtLiveEdge: false, LateWindows: 2,
                    Notice: "The captured app quit.", NoticeKind: CaptureEventKind.SourceQuit),
            },
        };
        var feed = new CorePlayerFeed();
        feed.Attach(player);

        var live = feed.Current.Live!;
        Assert.Equal(new Ui.LiveSnapshot("Safari", 8.5, true, 31.25, false, 2, "The captured app quit.", Ui.LiveNoticeKind.SourceQuit), live);
        Assert.Equal(Ui.PlayerMode.Live, feed.Current.Mode);

        player.Current = player.Current with { Live = new PlayerLive("System", 8.5, false) };
        Assert.Equal(new Ui.LiveSnapshot("System", 8.5, false, 0, true, 0, null, null), feed.Current.Live);
        foreach (var kind in Enum.GetValues<CaptureEventKind>())
        {
            player.Current = player.Current with { Live = new PlayerLive("x", 1, false, NoticeKind: kind, Notice: "n") };
            Assert.Equal(kind.ToString(), feed.Current.Live!.NoticeKind.ToString());
        }
    }

    [Fact]
    public void Changes_and_levels_come_through_once_a_player_is_attached()
    {
        var player = new StubPlayer();
        var feed = new CorePlayerFeed();
        var seen = new List<Ui.PlayerSnapshot>();
        feed.Changed += seen.Add;
        feed.Attach(player);
        Assert.Single(seen); // attaching announces the player's state

        player.Current = player.Current with { Status = PlayerStatus.Playing };
        player.Raise();
        Assert.Equal(Ui.PlayerStatus.Playing, seen[^1].Status);

        var peaks = new float[2];
        feed.ReadLevels(peaks, out var monitor, out var master);
        Assert.Equal(new[] { 0.5f, 0.5f }, peaks);
        Assert.Equal(0.25f, monitor);
        Assert.Equal(0.75f, master);
        Assert.Throws<InvalidOperationException>(() => feed.Attach(player));
    }

    private sealed class CountingBus : ICommandBus
    {
        public List<string> Ran { get; } = [];
        public IReadOnlyList<CommandSpec> Catalog { get; } = [];
        public Task<JsonElement> ExecuteAsync(string name, JsonElement args, IProgress<CommandProgress>? progress, CancellationToken ct)
        {
            Ran.Add(name);
            return Task.FromResult(JsonSerializer.SerializeToElement(new { ok = true }));
        }
    }

    [Fact]
    public async Task The_gated_bus_lets_reads_through_but_holds_everything_else_until_the_host_is_ready()
    {
        var inner = new CountingBus();
        var ready = new TaskCompletionSource();
        var bus = new GatedCommandBus(() => inner, ready.Task, () => null);
        var none = JsonSerializer.SerializeToElement(new { });

        await bus.ExecuteAsync("library.list", none, null, CancellationToken.None);
        Assert.Equal(new[] { "library.list" }, inner.Ran);

        var load = bus.ExecuteAsync("load", none, null, CancellationToken.None);
        await Task.Delay(50);
        Assert.False(load.IsCompleted);
        Assert.Single(inner.Ran);

        ready.SetResult();
        await load;
        Assert.Equal(new[] { "library.list", "load" }, inner.Ran);
    }

    [Fact]
    public async Task When_the_host_could_not_start_every_command_answers_with_the_reason_and_nothing_runs()
    {
        var inner = new CountingBus();
        const string reason = "Another Stem Splitter is already running.";
        var bus = new GatedCommandBus(() => inner, Task.CompletedTask, () => reason);
        var result = await bus.ExecuteAsync("play", JsonSerializer.SerializeToElement(new { }), null, CancellationToken.None);
        Assert.Equal(reason, result.GetProperty("error").GetProperty("message").GetString());
        Assert.Empty(inner.Ran);
    }

    private sealed class ThreadBus(int caller) : ICommandBus
    {
        public int OnCaller;
        public IReadOnlyList<CommandSpec> Catalog { get; } = [];
        public Task<JsonElement> ExecuteAsync(string name, JsonElement args, IProgress<CommandProgress>? progress, CancellationToken ct)
        {
            if (Environment.CurrentManagedThreadId == caller) Interlocked.Increment(ref OnCaller);
            return Task.FromResult(args);
        }
    }

    /// <summary>Asked many times, because a command only stayed on the UI thread when the pool was quick enough.</summary>
    [Fact]
    public void A_command_never_runs_on_the_thread_that_asked_for_it()
    {
        int onCaller = -1;
        var ui = new Thread(() =>
        {
            var inner = new ThreadBus(Environment.CurrentManagedThreadId);
            var bus = new GatedCommandBus(() => inner, Task.CompletedTask, () => null);
            var none = JsonSerializer.SerializeToElement(new { });
            for (int i = 0; i < 50_000; i++) bus.ExecuteAsync("play", none, null, CancellationToken.None).GetAwaiter().GetResult();
            onCaller = inner.OnCaller;
        });
        ui.Start();
        ui.Join();
        Assert.Equal(0, onCaller);
    }
}
