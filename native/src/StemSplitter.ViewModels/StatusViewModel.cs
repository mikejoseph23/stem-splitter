using CommunityToolkit.Mvvm.ComponentModel;
using StemSplitter.ViewModels.Display;
using StemSplitter.ViewModels.Localization;
using StemSplitter.ViewModels.State;

namespace StemSplitter.ViewModels;

/// <summary>How the status window's lamp behaves. The view picks color and motion from this.</summary>
public enum StatusKind
{
    /// <summary>Nothing open. Lamp off.</summary>
    Idle,

    /// <summary>Opening a file. Amber, quick pulse.</summary>
    Busy,

    /// <summary>First chunk separating. Amber, quick pulse.</summary>
    Loading,

    /// <summary>CPU tier: splitting the whole song before it plays. Amber, slow pulse, progress bar.</summary>
    Splitting,

    /// <summary>Playing or ready while separation continues ahead. Green, slow pulse, progress bar.</summary>
    Separating,

    /// <summary>Every chunk separated. Green, steady glow.</summary>
    Done,

    /// <summary>Waiting for the chunk under the playhead. Amber, fast pulse.</summary>
    Buffering,

    /// <summary>A live session is playing. Red "on air" glow.</summary>
    Live,

    /// <summary>Stopped by an error. Red, steady.</summary>
    Error,
}

/// <summary>The status window in the top bar: a lamp, a line of text, a smaller line, and an optional progress bar.</summary>
public sealed partial class StatusViewModel : ObservableObject
{
    [ObservableProperty]
    private StatusKind _kind = StatusKind.Idle;

    [ObservableProperty]
    private string _text = UiText.Get("Status.Ready");

    [ObservableProperty]
    private string _sub = UiText.Get("Status.DropAnywhere");

    /// <summary>0 to 1; shown when <see cref="ShowProgress"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressPercent))]
    private double _progress;

    /// <summary><see cref="Progress"/> in whole percent: the bar's value, which a screen reader reads as it is.</summary>
    public int ProgressPercent => (int)Math.Floor(Progress * 100 + 1e-9);

    [ObservableProperty]
    private bool _showProgress;

    /// <summary>Maps the player state (and a file being opened) onto the status window, as the web version does.</summary>
    public void Apply(PlayerSnapshot s, string? opening)
    {
        if (opening is not null)
        {
            Set(StatusKind.Busy, UiText.Format("Status.Opening", opening), UiText.Get("Status.ReadingFile"));
            return;
        }

        if (s.Mode == PlayerMode.Live && s.Live is { } live)
        {
            var delay = Format.Delay(live.DelaySeconds);
            if (s.Status == PlayerStatus.Error) Set(StatusKind.Error, UiText.Get("Status.LiveStopped"), UiText.Get("Status.SeeMessage"));
            else if (live.SecondsCaptured < live.DelaySeconds) Set(StatusKind.Buffering, UiText.Format("Status.ListeningTo", live.Source), UiText.Format("Status.SoundStartsIn", Math.Max(1, (int)Math.Ceiling(live.DelaySeconds - live.SecondsCaptured)), delay));
            else if (live.Notice is { Length: > 0 } notice && live.NoticeKind is LiveNoticeKind.SourceQuit or LiveNoticeKind.SilenceSuspected) Set(StatusKind.Buffering, UiText.Format("Status.LiveFrom", live.Source), UiText.Core(notice));
            else if (!live.AtLiveEdge) Set(StatusKind.Live, UiText.Format("Status.Replaying", live.Source), UiText.Format("Status.BehindLive", Format.Time(Math.Max(0, s.Duration - s.Position))));
            else if (s.Status == PlayerStatus.Paused) Set(StatusKind.Live, UiText.Format("Status.PausedOn", live.Source), UiText.Get("Status.StillListening"));
            else Set(StatusKind.Live, UiText.Format("Status.LiveFrom", live.Source), UiText.Format("Status.Behind", delay));
            return;
        }

        if (s.Track is not { } track)
        {
            if (s.Status == PlayerStatus.Error) Set(StatusKind.Error, UiText.Get("Status.CouldNotOpen"), UiText.Get("Status.SeeMessage"));
            else Set(StatusKind.Idle, UiText.Get("Status.Ready"), UiText.Get("Status.DropAnywhere"));
            return;
        }

        var ready = s.ChunksReady.Count > 0 ? s.ChunksReady : track.ChunksReady;
        var total = Math.Max(1, ready.Count);
        var done = ready.Count(r => r);

        switch (s.Status)
        {
            case PlayerStatus.Error:
                Set(StatusKind.Error, UiText.Get("Status.Stopped"), UiText.Get("Status.SeeMessage"));
                return;
            case PlayerStatus.Empty:
            case PlayerStatus.Loading:
                Set(StatusKind.Loading, UiText.Get("Status.FirstChunk"), UiText.Get("Status.ReadyInAMoment"));
                return;
            case PlayerStatus.Splitting:
            {
                var pct = (int)Math.Floor(100.0 * done / total);
                Set(StatusKind.Splitting, UiText.Get("Status.Splitting"), UiText.Format("Status.SplittingPercent", pct), (double)done / total);
                return;
            }
            case PlayerStatus.Buffering:
                Set(StatusKind.Buffering, UiText.Get("Status.Buffering"), UiText.Format("Status.SeparatingFrom", Format.Time(s.Position)));
                return;
            case PlayerStatus.Ended when done >= total:
                Set(StatusKind.Done, UiText.Get("Status.PlayedToEnd"), UiText.Get("Status.PlayAgain"), 1);
                return;
        }

        if (done >= total)
        {
            Set(StatusKind.Done, UiText.Get("Status.FullySeparated"), UiText.Get("Status.EveryStemReady"), 1);
            return;
        }

        // How far you can play from here without waiting.
        var chunkSec = track.ChunkSeconds;
        // A track can be known before its chunk list is (the first snapshot of a load): then nothing is ready yet.
        var i = chunkSec > 0 ? Math.Clamp((int)(s.Position / chunkSec), 0, total - 1) : 0;
        while (i < ready.Count && ready[i]) i++;
        var until = Math.Min(track.Duration, i * chunkSec);
        Set(StatusKind.Separating,
            s.Status == PlayerStatus.Playing ? UiText.Get("Status.PlayingWhileSeparating") : UiText.Get("Status.SeparatingStems"),
            UiText.Format("Status.ReadyTo", Format.Time(until), Format.Time(track.Duration)),
            (double)done / total);
    }

    /// <summary>The app is starting: loading the model and measuring this computer (first launch only). Shown until the first snapshot is applied.</summary>
    public void ApplyStarting(string text, string sub) => Set(StatusKind.Busy, text, sub);

    private void Set(StatusKind kind, string text, string sub, double? progress = null)
    {
        Kind = kind;
        Text = text;
        Sub = sub;
        ShowProgress = progress is not null;
        Progress = progress ?? 0;
    }
}
