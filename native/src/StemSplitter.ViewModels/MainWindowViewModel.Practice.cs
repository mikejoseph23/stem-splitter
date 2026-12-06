using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StemSplitter.Core.Platform;
using StemSplitter.ViewModels.Commands;
using StemSplitter.ViewModels.Display;
using StemSplitter.ViewModels.Localization;
using StemSplitter.ViewModels.State;
using CountInMath = StemSplitter.Core.Player.CountInMath;

namespace StemSplitter.ViewModels;

/// <summary>A loop asked for on the waveform: a Shift-drag across it, or one edge dragged.</summary>
/// <param name="Start">Where it starts, in seconds, as the pointer put it (the player snaps it).</param>
/// <param name="End">Where it ends, in seconds.</param>
/// <param name="SnapStart">The start was moved (a dragged edge leaves the other end where it is).</param>
/// <param name="SnapEnd">The end was moved.</param>
/// <param name="Free">The bypass key was held: the edges stay where the pointer put them.</param>
public sealed record LoopRequest(double Start, double End, bool SnapStart = true, bool SnapEnd = true, bool Free = false);

public sealed partial class MainWindowViewModel
{
    // ---------------------------------------------------------------- the beat grid

    /// <summary>The open track's tempo and grid summary, or null (no track, live mode).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTempo), nameof(CorrectionTip), nameof(TempoNudgeText), nameof(IsNudged), nameof(IsBeatsPerBar3),
        nameof(IsBeatsPerBar4), nameof(IsBeatsPerBar6), nameof(TempoSourceText), nameof(IsTempoTapped))]
    [NotifyCanExecuteChangedFor(nameof(HalfTempoCommand), nameof(DoubleTempoCommand), nameof(NudgeEarlierCommand), nameof(NudgeLaterCommand),
        nameof(PickBeatsPerBarCommand), nameof(BarStartsHereCommand), nameof(UseDetectedTempoCommand))]
    private TempoSnapshot? _tempo;

    /// <summary>The beats and bars the waveform marks, and the snap rule for dragging loop edges; null until <c>tempo.grid</c> answers.</summary>
    [ObservableProperty]
    private BeatGuide? _beatGrid;

    /// <summary>What loop edges snap to (the <c>loop.snap</c> setting; the Practice menu's radio items change it).</summary>
    [ObservableProperty]
    private LoopSnap _snapMode = LoopSnap.Beat;

    /// <summary>The latest fetch of the grid (tests wait on it).</summary>
    public Task GridFetch { get; private set; } = Task.CompletedTask;

    private string? _guideTrack;
    private long _guideRevision = -1;

    /// <summary>Asks for the grid again when the track or the snapshot's revision moved. Off the UI thread; the answer is applied on it.</summary>
    private void FollowGrid(PlayerSnapshot s, bool live)
    {
        var track = live ? null : s.Track;
        var tempo = live ? null : s.Tempo;
        if (track is null || tempo is null)
        {
            _guideTrack = null;
            _guideRevision = -1;
            BeatGrid = null;
            return;
        }
        if (track.Id == _guideTrack && tempo.Revision == _guideRevision) return;
        if (track.Id != _guideTrack) BeatGrid = null;
        _guideTrack = track.Id;
        _guideRevision = tempo.Revision;
        GridFetch = FetchGrid(track.Id, tempo.Revision, track.SampleRate);
    }

    private async Task FetchGrid(string id, long revision, int sampleRate)
    {
        var result = await Task.Run(() => _bus.RunAsync<UiTempoGrid>(UiCommandNames.TempoGrid)).ConfigureAwait(false);
        var guide = result.Ok ? BeatGuide.From(result.Value!, sampleRate) : null;
        void Apply()
        {
            if (_guideTrack != id || _guideRevision != revision) return; // a newer revision is on its way
            BeatGrid = guide;
            UpdatePractice();
        }
        if (_dispatcher.CheckAccess()) Apply();
        else _dispatcher.Post(Apply);
    }

    /// <summary>Where a loop edge would land while it is dragged: the snap mode's rule, or where the pointer is with the bypass key.</summary>
    public double SnapPreview(double seconds, bool free) => free || BeatGrid is not { HasGrid: true } g ? seconds : g.Snap(seconds, SnapMode);

    /// <summary>The bypass key's name in a sentence, for this OS ("Option", "Alt", "Alt or Ctrl").</summary>
    public static string BypassKeyName => SnapBypass.KeyName(PlatformWording.Current);

    private string SnapName(LoopSnap snap) => snap switch { LoopSnap.Bar => "bar", LoopSnap.Off => "off", _ => "beat" };

    /// <summary>Sets the loop from the waveform: only the moved ends snap, and none with the bypass key.</summary>
    public Task SetLoop(LoopRequest request)
    {
        var snap = request.Free ? "off" : SnapName(SnapMode);
        if (request.SnapStart && !request.SnapEnd) return RunLoop(UiCommandNames.LoopSet, new { start = request.Start, snap });
        if (request.SnapEnd && !request.SnapStart) return RunLoop(UiCommandNames.LoopSet, new { end = request.End, snap });
        return RunLoop(UiCommandNames.LoopSet, new { start = request.Start, end = request.End, snap });
    }

    // ---------------------------------------------------------------- the Practice menu

    /// <summary>The Practice menu (the Mac menu bar) and the waveform's right-click menu, in order.</summary>
    public IReadOnlyList<PracticeItem> PracticeItems { get; private set; } = [];

    /// <summary>Why the loop presets (or every item) cannot be used now, shown at the top of the right-click menu; null when they can.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPracticeReason))]
    private string? _practiceReason;

    /// <summary>The right-click menu starts with a line saying why items are dimmed.</summary>
    public bool HasPracticeReason => PracticeReason is not null;

    private void BuildPractice()
    {
        PracticeItem Item(PracticeAction a, Func<Task> run, bool radio = false, bool separator = false) =>
            new(a, PracticeItem.HeaderFor(a), run, radio, separator);
        PracticeItems =
        [
            Item(PracticeAction.Loop1Bar, () => LoopBars(1)),
            Item(PracticeAction.Loop2Bars, () => LoopBars(2)),
            Item(PracticeAction.Loop4Bars, () => LoopBars(4)),
            Item(PracticeAction.Loop8Bars, () => LoopBars(8)),
            Item(PracticeAction.HalveLoop, () => RunLoop(UiCommandNames.LoopScale, new { change = "half" }), separator: true),
            Item(PracticeAction.DoubleLoop, () => RunLoop(UiCommandNames.LoopScale, new { change = "double" })),
            Item(PracticeAction.MoveLoopBack, () => RunLoop(UiCommandNames.LoopShift, new { direction = "back" })),
            Item(PracticeAction.MoveLoopForward, () => RunLoop(UiCommandNames.LoopShift, new { direction = "forward" })),
            Item(PracticeAction.ClearLoop, () => RunLoop(UiCommandNames.LoopClear)),
            Item(PracticeAction.SnapToBeats, () => SetSnapMode(LoopSnap.Beat), radio: true, separator: true),
            Item(PracticeAction.SnapToBars, () => SetSnapMode(LoopSnap.Bar), radio: true),
            Item(PracticeAction.SnapOff, () => SetSnapMode(LoopSnap.Off), radio: true),
            Item(PracticeAction.SpeedTrainer, OpenSpeedTrainer, separator: true),
        ];
        UpdatePractice();
    }

    /// <summary>A loop of <paramref name="bars"/> bars from the bar (or beat) at the playhead (the presets).</summary>
    public Task LoopBars(int bars) => RunLoop(UiCommandNames.LoopBars, new { count = bars });

    /// <summary>
    /// "Speed trainer…": a placeholder until the trainer sheet lands (B9), which this opens. Raised for the head.
    /// </summary>
    public event EventHandler? SpeedTrainerRequested;

    /// <summary>Opens the speed trainer (the Practice menu).</summary>
    public Task OpenSpeedTrainer()
    {
        SpeedTrainerRequested?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    /// <summary>Changes what loop edges snap to; the setting is kept for next time.</summary>
    public async Task SetSnapMode(LoopSnap mode)
    {
        var before = SnapMode;
        SnapMode = mode;
        UpdatePractice();
        if (await _bus.RunAsync(UiCommandNames.SettingsSet, new { loopSnap = SnapName(mode) }) is { } error)
        {
            SnapMode = before;
            UpdatePractice();
            ShowError(error);
        }
    }

    private static LoopSnap ParseSnap(string? name) => name switch { "bar" => LoopSnap.Bar, "off" => LoopSnap.Off, _ => LoopSnap.Beat };

    /// <summary>Reads the snap setting (start-up).</summary>
    private void ApplySnapSetting(string? name)
    {
        SnapMode = ParseSnap(name);
        UpdatePractice();
    }

    /// <summary>Sets every Practice item's enabled state, check and reason from the state.</summary>
    private void UpdatePractice()
    {
        if (PracticeItems.Count == 0) return;
        bool live = IsLiveView, track = _state.Track is not null && !live, loop = track && Loop is not null;
        bool grid = track && BeatGrid is { HasGrid: true };
        string? whole = live ? UiText.Core(StemSplitter.Core.Player.StemPlayer.LoopNotLive) : !track ? UiText.Get("Practice.NoSong") : null;
        string noGrid = UiText.Get("Practice.NoGrid");
        string noLoop = UiText.Get("Practice.NoLoop");
        foreach (var item in PracticeItems)
        {
            switch (item.Action)
            {
                case PracticeAction.Loop1Bar or PracticeAction.Loop2Bars or PracticeAction.Loop4Bars or PracticeAction.Loop8Bars:
                    item.Set(grid, whole ?? noGrid);
                    break;
                case PracticeAction.HalveLoop or PracticeAction.DoubleLoop or PracticeAction.MoveLoopBack or PracticeAction.MoveLoopForward or PracticeAction.ClearLoop:
                    item.Set(loop, whole ?? noLoop);
                    break;
                case PracticeAction.SnapToBeats:
                    item.Set(!live, whole, SnapMode == LoopSnap.Beat);
                    break;
                case PracticeAction.SnapToBars:
                    item.Set(!live, whole, SnapMode == LoopSnap.Bar);
                    break;
                case PracticeAction.SnapOff:
                    item.Set(!live, whole, SnapMode == LoopSnap.Off);
                    break;
                default:
                    item.Set(track, whole);
                    break;
            }
        }
        PracticeReason = whole ?? (grid || BeatGrid is null && track ? null : noGrid);
    }

    // ---------------------------------------------------------------- tempo corrections (the count-in popover)

    /// <summary>There is a tempo to correct (detected, tapped or typed); the corrections wait for one.</summary>
    public bool HasTempo => Tempo is { Bpm: not null, Source: not TempoSource.None };

    /// <summary>The corrections' tooltip while they wait for a tempo; null once there is one.</summary>
    public string? CorrectionTip => HasTempo ? null : UiText.Get("Main.TempoFirst");

    /// <summary>The nudge between its arrows: "0 ms", "+20 ms", "−10 ms".</summary>
    public string TempoNudgeText
    {
        get
        {
            var ms = Math.Round(Tempo?.NudgeMs ?? 0);
            var number = Math.Abs(ms).ToString("0", CultureInfo.CurrentCulture);
            return UiText.Format("Main.NudgeMs", ms > 0 ? "+" + number : ms < 0 ? "−" + number : number);
        }
    }

    /// <summary>The grid is moved (the nudge reads in the accent colour).</summary>
    public bool IsNudged => Math.Round(Tempo?.NudgeMs ?? 0) != 0;

    public bool IsBeatsPerBar3 => Tempo?.BeatsPerBar == 3;

    public bool IsBeatsPerBar4 => (Tempo?.BeatsPerBar ?? 4) == 4;

    public bool IsBeatsPerBar6 => Tempo?.BeatsPerBar == 6;

    /// <summary>"Starts here" has been pressed on this track (it stays lit until "Use detected" or another track).</summary>
    [ObservableProperty]
    private bool _isBarStartSet;

    // The factor last sent for the open track (the snapshot carries the tempo in effect, not the factor behind it).
    private double? _factorSent;

    /// <summary>The tempo in effect halved (124 becomes 62).</summary>
    [RelayCommand(CanExecute = nameof(HasTempo))]
    public Task HalfTempo() => ChangeFactor(doubled: false);

    /// <summary>The tempo in effect doubled (62 becomes 124).</summary>
    [RelayCommand(CanExecute = nameof(HasTempo))]
    public Task DoubleTempo() => ChangeFactor(doubled: true);

    /// <summary>Every beat 10 ms earlier.</summary>
    [RelayCommand(CanExecute = nameof(HasTempo))]
    public Task NudgeEarlier() => RunCountIn(UiCommandNames.TempoSet, new { nudge = Math.Round(Tempo?.NudgeMs ?? 0) - NudgeStepMs });

    /// <summary>Every beat 10 ms later.</summary>
    [RelayCommand(CanExecute = nameof(HasTempo))]
    public Task NudgeLater() => RunCountIn(UiCommandNames.TempoSet, new { nudge = Math.Round(Tempo?.NudgeMs ?? 0) + NudgeStepMs });

    /// <summary>The 3, 4 and 6 buttons: beats in a bar, as text.</summary>
    [RelayCommand(CanExecute = nameof(HasTempo))]
    public Task PickBeatsPerBar(string? beats) =>
        int.TryParse(beats, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? RunCountIn(UiCommandNames.TempoSet, new { beatsPerBar = n }) : Task.CompletedTask;

    /// <summary>Bar 1 starts on the beat nearest the playhead.</summary>
    [RelayCommand(CanExecute = nameof(HasTempo))]
    public async Task BarStartsHere()
    {
        await RunCountIn(UiCommandNames.TempoSet, new { barStart = "here" });
        IsBarStartSet = true;
    }

    /// <summary>How far one press of a nudge arrow moves the grid, in milliseconds.</summary>
    public const double NudgeStepMs = 10;

    private Task ChangeFactor(bool doubled)
    {
        if (Tempo?.Bpm is not { } bpm) return Task.CompletedTask;
        double? factor = _factorSent ?? (Tempo.Source == TempoSource.Detected ? 1 : InferFactor(bpm, CountIn?.DetectedBpm));
        if (factor is { } f)
        {
            var next = doubled ? f * 2 : f / 2;
            if (next is 0.5 or 1 or 2)
            {
                _factorSent = next;
                return RunCountIn(UiCommandNames.TempoSet, new { factor = next == 0.5 ? "half" : next == 2 ? "double" : "normal" });
            }
        }
        // A typed or tapped tempo (or a factor at its end): the new tempo itself, which keeps the grid's anchor.
        var target = Math.Round(doubled ? bpm * 2 : bpm / 2, 1);
        if (!CountInMath.IsValidBpm(target)) { ShowError(UiText.Get("Main.TempoOutOfRange")); return Task.CompletedTask; }
        _factorSent = 1;
        return RunCountIn(UiCommandNames.TempoSet, new { bpm = target });
    }

    /// <summary>The factor a corrected tempo has over the detected one, when it is plainly half, the same or double; else null.</summary>
    private static double? InferFactor(double bpm, double? detected)
    {
        if (detected is not > 0 || bpm <= 0) return null;
        var ratio = bpm / detected.Value;
        foreach (var f in new[] { 0.5, 1.0, 2.0 }) if (Math.Abs(ratio / f - 1) < 0.01) return f;
        return null;
    }

    /// <summary>Forgets every correction (the factor, nudge, bars and typed tempo) and goes back to the detected grid.</summary>
    private void ForgetCorrections()
    {
        _factorSent = null;
        IsBarStartSet = false;
    }
}
