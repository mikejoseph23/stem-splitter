using StemSplitter.Core.Player;
using StemSplitter.ViewModels.State;
using Core = StemSplitter.Core;

namespace StemSplitter.App.State;

/// <summary>
/// The window's state feed over the core player. The view models read <see cref="IPlayerStateFeed"/> (the UI's own
/// snapshot types); the core owns <see cref="IPlayer"/>. Hosting cannot reference the view models, so this adapter lives
/// in the head and is the one place that maps the core's snapshot and track onto the UI's.
/// </summary>
/// <remarks>
/// The player is attached once the host has started (building it loads the model, which the window must not wait for);
/// until then the feed is the empty player. <see cref="Current"/> keeps the mapped <see cref="TrackInfo"/> and stem list
/// the same instances while the core's are the same, because the view model compares the track by reference to decide
/// whether anything but the position changed.
/// </remarks>
public sealed class CorePlayerFeed : IPlayerStateFeed
{
    private IPlayer? _player;
    private PlayerTrack? _coreTrack;
    private TrackInfo? _track;
    private IReadOnlyList<PlayerStem>? _coreStems;
    private IReadOnlyList<StemSnapshot> _stems = [];
    private readonly object _gate = new();

    /// <inheritdoc />
    public event Action<ViewModels.State.PlayerSnapshot>? Changed;

    /// <inheritdoc />
    public event Action<SplitNews>? SplitChanged;

    /// <summary>
    /// Starts telling how every split goes, also of songs another app asked for. Attach the player first: a failure must
    /// reach the alert bar before it is told here.
    /// </summary>
    public void AttachSplits(Core.Jobs.ISplitRequests splits, Func<string, string?> titleOf) =>
        splits.SubscribeSplits(s => SplitChanged?.Invoke(new SplitNews(s.SongId, titleOf(s.SongId), s.State, s.Ready, s.Total ?? 0,
            s.State == Core.Jobs.SplitState.Done ? splits.SplitQueue().Count(q => q.SongId != s.SongId) : 0, s.Failure?.Message)));

    /// <summary>Starts following <paramref name="player"/> and announces its state.</summary>
    public void Attach(IPlayer player)
    {
        lock (_gate)
        {
            if (_player is not null) throw new InvalidOperationException("The feed already follows a player.");
            _player = player;
        }
        player.Changed += OnPlayerChanged;
        Changed?.Invoke(Current);
    }

    /// <inheritdoc />
    public ViewModels.State.PlayerSnapshot Current
    {
        get
        {
            var player = _player;
            return player is null ? ViewModels.State.PlayerSnapshot.Empty : Map(player.Current);
        }
    }

    /// <inheritdoc />
    public void ReadLevels(Span<float> stemPeaks, out float monitorPeak, out float masterPeak)
    {
        var player = _player;
        if (player is null)
        {
            stemPeaks.Clear();
            monitorPeak = 0;
            masterPeak = 0;
            return;
        }
        player.ReadLevels(stemPeaks, out monitorPeak, out masterPeak);
    }

    private void OnPlayerChanged(Core.Player.PlayerSnapshot snapshot) => Changed?.Invoke(Map(snapshot));

    /// <summary>The core snapshot as the UI's. The track and stems keep their identity while the core's do.</summary>
    private ViewModels.State.PlayerSnapshot Map(Core.Player.PlayerSnapshot s)
    {
        TrackInfo? track;
        IReadOnlyList<StemSnapshot> stems;
        lock (_gate)
        {
            if (!ReferenceEquals(s.Track, _coreTrack))
            {
                _coreTrack = s.Track;
                _track = s.Track is null ? null : MapTrack(s.Track);
            }
            if (!ReferenceEquals(s.Stems, _coreStems))
            {
                _coreStems = s.Stems;
                _stems = s.Stems.Select(x => new StemSnapshot(x.Name, x.GainDb, x.Mute, x.Solo)).ToArray();
            }
            track = _track;
            stems = _stems;
        }

        return new ViewModels.State.PlayerSnapshot
        {
            Mode = s.Mode == Core.Player.PlayerMode.Live ? ViewModels.State.PlayerMode.Live : ViewModels.State.PlayerMode.File,
            Status = MapStatus(s.Status),
            Position = s.Position,
            Duration = s.Duration,
            Track = track,
            ChunksReady = s.ChunksReady,
            Stems = stems,
            MasterDb = s.MasterDb,
            SoloOthersDb = s.SoloOthersDb,
            Speed = s.Speed,
            Transpose = s.Transpose,
            Tier = s.Tier == Core.Hardware.HardwareTier.Gpu ? HardwareTier.Gpu : HardwareTier.Cpu,
            Live = s.Live is { } live ? MapLive(live) : null,
            Monitor = new MonitorSnapshot(s.Monitor.Device, s.Monitor.On, s.Monitor.GainDb),
            Recording = new RecordingSnapshot(s.Recording.Active, s.Recording.Path, s.Recording.Seconds, s.Recording.Error),
            Loop = s.Loop is { } loop ? new LoopSnapshot(loop.Start, loop.End, loop.On, MapSnap(loop.Snap), loop.Bars) : null,
            CountIn = s.CountIn is { } ci ? new CountInSnapshot(ci.On, ci.Beats, ci.Bpm, ci.FromLoopStart, ci.Beat, MapSource(ci.Source), ci.DetectedBpm, ci.Confidence) : null,
            Tempo = s.Tempo is { } t ? new TempoSnapshot(t.Bpm, MapSource(t.Source), t.DetectedFrom is { } from ? MapOrigin(from) : null, t.Confidence, t.BeatsPerBar,
                t.BarStart, t.NudgeMs, t.Revision, MapFactor(t.Factor)) : null,
            Trainer = s.Trainer is { } tr ? new TrainerSnapshot(tr.On, tr.Start, tr.Step, tr.Every, tr.Target, tr.Pass, tr.PassesLeft, tr.Done) : null,
            Error = s.Error,
        };
    }

    private static StemSplitter.ViewModels.State.TempoSource MapSource(Core.Player.TempoSource source) => source switch
    {
        Core.Player.TempoSource.Detected => StemSplitter.ViewModels.State.TempoSource.Detected,
        Core.Player.TempoSource.Tapped => StemSplitter.ViewModels.State.TempoSource.Tapped,
        _ => StemSplitter.ViewModels.State.TempoSource.None,
    };

    private static StemSplitter.ViewModels.State.LoopSnap MapSnap(Core.Player.LoopSnap snap) => snap switch
    {
        Core.Player.LoopSnap.Beat => StemSplitter.ViewModels.State.LoopSnap.Beat,
        Core.Player.LoopSnap.Bar => StemSplitter.ViewModels.State.LoopSnap.Bar,
        _ => StemSplitter.ViewModels.State.LoopSnap.Off,
    };

    private static StemSplitter.ViewModels.State.TempoOrigin MapOrigin(Core.Player.TempoOrigin origin) =>
        origin == Core.Player.TempoOrigin.Others ? StemSplitter.ViewModels.State.TempoOrigin.Others : StemSplitter.ViewModels.State.TempoOrigin.Drums;

    private static StemSplitter.ViewModels.State.TempoFactor MapFactor(Core.Player.TempoFactor factor) => factor switch
    {
        Core.Player.TempoFactor.Half => StemSplitter.ViewModels.State.TempoFactor.Half,
        Core.Player.TempoFactor.Double => StemSplitter.ViewModels.State.TempoFactor.Double,
        _ => StemSplitter.ViewModels.State.TempoFactor.Normal,
    };

    private static LiveSnapshot MapLive(PlayerLive live) => new(
        live.Source,
        live.DelaySeconds,
        live.KeepingStems,
        live.SecondsCaptured,
        live.AtLiveEdge,
        live.LateWindows,
        live.Notice,
        live.NoticeKind is { } kind ? (LiveNoticeKind)Enum.Parse(typeof(LiveNoticeKind), kind.ToString()) : null);

    /// <summary>The core's track as the UI's <see cref="TrackInfo"/>: the one place the two are mapped.</summary>
    public static TrackInfo MapTrack(PlayerTrack t) => new()
    {
        Id = t.Id,
        Title = t.Title,
        Model = t.Model,
        Sources = t.Sources,
        SampleRate = t.SampleRate,
        NumSamples = t.NumSamples,
        Duration = t.Duration,
        ChunkSamples = t.ChunkSamples,
        NumChunks = t.NumChunks,
        ChunksReady = t.ChunksReady,
        Complete = t.Complete,
        Kind = t.Kind == Core.Library.TrackKind.Capture ? "capture" : "file",
        LastUsed = t.Used,
    };

    private static ViewModels.State.PlayerStatus MapStatus(Core.Player.PlayerStatus status) => status switch
    {
        Core.Player.PlayerStatus.Empty => ViewModels.State.PlayerStatus.Empty,
        Core.Player.PlayerStatus.Loading => ViewModels.State.PlayerStatus.Loading,
        Core.Player.PlayerStatus.Splitting => ViewModels.State.PlayerStatus.Splitting,
        Core.Player.PlayerStatus.Ready => ViewModels.State.PlayerStatus.Ready,
        Core.Player.PlayerStatus.Playing => ViewModels.State.PlayerStatus.Playing,
        Core.Player.PlayerStatus.Paused => ViewModels.State.PlayerStatus.Paused,
        Core.Player.PlayerStatus.Buffering => ViewModels.State.PlayerStatus.Buffering,
        Core.Player.PlayerStatus.Ended => ViewModels.State.PlayerStatus.Ended,
        _ => ViewModels.State.PlayerStatus.Error,
    };
}
