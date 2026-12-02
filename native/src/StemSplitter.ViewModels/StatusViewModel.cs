using CommunityToolkit.Mvvm.ComponentModel;
using StemSplitter.ViewModels.Display;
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
    private string _text = "Ready for a song";

    [ObservableProperty]
    private string _sub = "Drop a file anywhere";

    /// <summary>0 to 1; shown when <see cref="ShowProgress"/>.</summary>
    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private bool _showProgress;

    /// <summary>Maps the player state (and a file being opened) onto the status window, as the web version does.</summary>
    public void Apply(PlayerSnapshot s, string? opening)
    {
        if (opening is not null)
        {
            Set(StatusKind.Busy, $"Opening {opening}", "Reading the file");
            return;
        }

        if (s.Mode == PlayerMode.Live && s.Live is { } live)
        {
            var behind = Format.Seconds(live.DelaySeconds);
            if (s.Status == PlayerStatus.Error) Set(StatusKind.Error, "Live capture stopped", "See the message above");
            else if (live.SecondsCaptured < live.DelaySeconds) Set(StatusKind.Buffering, $"Listening to {live.Source}", $"Sound starts in {Math.Max(1, (int)Math.Ceiling(live.DelaySeconds - live.SecondsCaptured))} s, {behind} behind");
            else if (live.Notice is { Length: > 0 } notice && live.NoticeKind is LiveNoticeKind.SourceQuit or LiveNoticeKind.SilenceSuspected) Set(StatusKind.Buffering, $"Live from {live.Source}", notice);
            else if (!live.AtLiveEdge) Set(StatusKind.Live, $"Replaying {live.Source}", $"{Format.Time(Math.Max(0, s.Duration - s.Position))} behind live");
            else if (s.Status == PlayerStatus.Paused) Set(StatusKind.Live, $"Paused on {live.Source}", "Still listening; resume to catch up");
            else Set(StatusKind.Live, $"Live from {live.Source}", $"{behind} behind");
            return;
        }

        if (s.Track is not { } track)
        {
            if (s.Status == PlayerStatus.Error) Set(StatusKind.Error, "Could not open that file", "See the message above");
            else Set(StatusKind.Idle, "Ready for a song", "Drop a file anywhere");
            return;
        }

        var ready = s.ChunksReady.Count > 0 ? s.ChunksReady : track.ChunksReady;
        var total = Math.Max(1, ready.Count);
        var done = ready.Count(r => r);

        switch (s.Status)
        {
            case PlayerStatus.Error:
                Set(StatusKind.Error, "Stopped", "See the message above");
                return;
            case PlayerStatus.Empty:
            case PlayerStatus.Loading:
                Set(StatusKind.Loading, "Separating the first chunk", "Playback is ready in a moment");
                return;
            case PlayerStatus.Splitting:
            {
                var pct = (int)Math.Floor(100.0 * done / total);
                Set(StatusKind.Splitting, "Splitting before playback", $"{pct}% done; plays when it finishes", (double)done / total);
                return;
            }
            case PlayerStatus.Buffering:
                Set(StatusKind.Buffering, "Buffering", $"Separating from {Format.Time(s.Position)}");
                return;
            case PlayerStatus.Ended when done >= total:
                Set(StatusKind.Done, "Played to the end", "Press Space to play it again", 1);
                return;
        }

        if (done >= total)
        {
            Set(StatusKind.Done, "Fully separated", "Every stem is ready to the end", 1);
            return;
        }

        // How far you can play from here without waiting.
        var chunkSec = track.ChunkSeconds;
        // A track can be known before its chunk list is (the first snapshot of a load): then nothing is ready yet.
        var i = chunkSec > 0 ? Math.Clamp((int)(s.Position / chunkSec), 0, total - 1) : 0;
        while (i < ready.Count && ready[i]) i++;
        var until = Math.Min(track.Duration, i * chunkSec);
        Set(StatusKind.Separating,
            s.Status == PlayerStatus.Playing ? "Playing while separating" : "Separating stems",
            $"Ready to {Format.Time(until)} of {Format.Time(track.Duration)}",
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
