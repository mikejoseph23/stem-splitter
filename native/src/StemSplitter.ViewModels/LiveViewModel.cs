using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StemSplitter.Core.Platform;
using StemSplitter.ViewModels.Commands;
using StemSplitter.ViewModels.Display;
using StemSplitter.ViewModels.Localization;
using StemSplitter.ViewModels.State;

namespace StemSplitter.ViewModels;

/// <summary>
/// Live capture: the source picker (apps, System, input devices, with permission-needed and not-supported states)
/// and the live status (source, the session's fixed delay, whether stems are kept).
/// </summary>
public sealed partial class LiveViewModel : ObservableObject
{
    private readonly BusClient _bus;
    private readonly Action<string> _onError;
    private readonly Func<Task>? _onStopped;
    private readonly IAppIcons? _icons;
    private readonly Dictionary<string, AppIcon?> _iconCache = new(StringComparer.Ordinal);

    /// <summary>The size app icons are read at: the rows draw them at 40 points, so this is sharp on a Retina display.</summary>
    public const int IconPixels = 96;

    /// <param name="bus">The command bus.</param>
    /// <param name="onError">Shows a sentence to the user.</param>
    /// <param name="onStopped">Runs after a session stops (the window reads the library again, so a kept session shows up in the drawer).</param>
    /// <param name="icons">Reads apps' icons; null (or a seam that cannot) leaves every app on the plain tile.</param>
    public LiveViewModel(BusClient bus, Action<string> onError, Func<Task>? onStopped = null, IAppIcons? icons = null)
    {
        _bus = bus;
        _onError = onError;
        _onStopped = onStopped;
        _icons = icons is { Availability.Supported: true } ? icons : null;
    }

    // ---------------------------------------------------------------- picker

    [ObservableProperty]
    private bool _isPickerOpen;

    /// <summary>Apps playing now.</summary>
    public ObservableCollection<CaptureSourceItemViewModel> Apps { get; } = [];

    /// <summary>Apps that are open but not playing: choosing one waits for it to play.</summary>
    public ObservableCollection<CaptureSourceItemViewModel> IdleApps { get; } = [];

    /// <summary>True when any app is playing now.</summary>
    public bool HasApps => Apps.Count > 0;

    /// <summary>True when any open app is not playing.</summary>
    public bool HasIdleApps => IdleApps.Count > 0;

    /// <summary>"System": everything this computer plays.</summary>
    public ObservableCollection<CaptureSourceItemViewModel> SystemSources { get; } = [];

    /// <summary>Input devices (an instrument or a microphone).</summary>
    public ObservableCollection<CaptureSourceItemViewModel> Inputs { get; } = [];

    /// <summary>When app and system capture cannot work here, the capability's reason; otherwise null.</summary>
    [ObservableProperty]
    private string? _appsUnsupportedReason;

    /// <summary>When capture from a device cannot work here, the reason; otherwise null.</summary>
    [ObservableProperty]
    private string? _inputsUnsupportedReason;

    /// <summary>When the tier refuses live capture, its sentence; otherwise null. Hides every source.</summary>
    [ObservableProperty]
    private string? _tierRefusal;

    /// <summary>System audio permission: the prompt has not been shown yet.</summary>
    [ObservableProperty]
    private bool _systemAudioNeedsAsking;

    /// <summary>System audio permission was refused; the user has to change it in System Settings.</summary>
    [ObservableProperty]
    private bool _systemAudioDenied;

    /// <summary>Microphone permission: not asked yet.</summary>
    [ObservableProperty]
    private bool _microphoneNeedsAsking;

    /// <summary>Microphone permission was refused.</summary>
    [ObservableProperty]
    private bool _microphoneDenied;

    /// <summary>App and System rows can be started (supported, permitted, the tier allows it).</summary>
    public bool AppsReady => TierRefusal is null && AppsUnsupportedReason is null && !SystemAudioNeedsAsking && !SystemAudioDenied;

    /// <summary>Input rows can be started.</summary>
    public bool InputsReady => TierRefusal is null && InputsUnsupportedReason is null && !MicrophoneNeedsAsking && !MicrophoneDenied;

    /// <summary>What to say when system audio was refused.</summary>
    public string SystemAudioDeniedText => UiText.Core(PlatformWording.SystemAudioDeniedHint(PlatformWording.Current));

    /// <summary>What to say when the microphone was refused.</summary>
    public string MicrophoneDeniedText => UiText.Core(PlatformWording.MicrophoneDeniedHint(PlatformWording.Current));

    /// <summary>Opens the picker and reads what can be captured.</summary>
    [RelayCommand]
    public async Task OpenPicker()
    {
        IsPickerOpen = true;
        await RefreshSources();
        if (!UiText.IsModelNotSetUp(TierRefusal)) return;
        IsPickerOpen = false; // nothing in it can be started: the window shows the setup instead
        _onError(TierRefusal!);
    }

    /// <summary>Closes the picker.</summary>
    [RelayCommand]
    public void ClosePicker() => IsPickerOpen = false;

    /// <summary>Reads sources, capabilities and permissions again.</summary>
    [RelayCommand]
    public async Task RefreshSources()
    {
        var result = await _bus.RunAsync<CaptureSourcesResult>(UiCommandNames.CaptureSources);
        if (!result.Ok) { _onError(result.Error!); return; }
        var r = result.Value!;
        TierRefusal = r.TierRefusal;
        AppsUnsupportedReason = r.App.Supported && r.System.Supported ? null : r.App.Reason ?? r.System.Reason ?? UiText.Get("Live.AppsUnsupported");
        InputsUnsupportedReason = r.Input.Supported ? null : r.Input.Reason ?? UiText.Get("Live.InputsUnsupported");
        SystemAudioNeedsAsking = r.SystemAudioPermission is "notDetermined" or "unknown";
        SystemAudioDenied = r.SystemAudioPermission == "denied";
        MicrophoneNeedsAsking = r.MicrophonePermission is "notDetermined" or "unknown";
        MicrophoneDenied = r.MicrophonePermission == "denied";

        Fill(Apps, r.Sources.Where(s => s.Kind == "app" && !s.Idle));
        Fill(IdleApps, r.Sources.Where(s => s.Kind == "app" && s.Idle));
        Fill(SystemSources, r.Sources.Where(s => s.Kind == "system"));
        Fill(Inputs, r.Sources.Where(s => s.Kind == "input"));
        OnPropertyChanged(nameof(AppsReady));
        OnPropertyChanged(nameof(InputsReady));
        OnPropertyChanged(nameof(HasApps));
        OnPropertyChanged(nameof(HasIdleApps));
        await LoadIcons(Apps.Concat(IdleApps).ToList());
    }

    /// <summary>Reads the icons of the apps listed (once per app; they are kept), off the UI thread.</summary>
    private async Task LoadIcons(IReadOnlyList<CaptureSourceItemViewModel> apps)
    {
        if (_icons is null) return;
        foreach (var app in apps)
        {
            app.Icon = await IconFor(app.Kind, app.Id, app.Name);
            if (app.Name == SourceName && app.Icon is not null) SourceIcon ??= app.Icon;
        }
    }

    private async Task<AppIcon?> IconFor(string kind, string id, string name)
    {
        if (_icons is null || kind != "app") return null;
        if (_iconCache.TryGetValue(id, out var known)) return known;
        var target = new CaptureTarget(CaptureKind.App, id, name);
        AppIcon? icon;
        try { icon = await Task.Run(() => _icons.For(target, IconPixels)); }
        catch (Exception ex) when (ex is not OperationCanceledException) { icon = null; } // a plain tile, never an error
        _iconCache[id] = icon;
        return icon;
    }

    /// <summary>The icon of the app being heard, beside "Listening to"; null for System, a device, or an app without one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSourceIcon))]
    private AppIcon? _sourceIcon;

    /// <summary>The live view shows the app's icon.</summary>
    public bool HasSourceIcon => SourceIcon is not null;

    partial void OnSourceNameChanged(string value)
    {
        SourceIcon = null;
        if (_icons is not null && value.Length > 0) _ = FindSourceIcon(value);
    }

    /// <summary>
    /// The icon of the app a session listens to. The player state names only the source, so the app is looked up among
    /// what can be captured (the Debug menu and the CLI start sessions without the drawer).
    /// </summary>
    private async Task FindSourceIcon(string name)
    {
        var listed = Apps.Concat(IdleApps).FirstOrDefault(a => a.Name == name);
        AppIcon? icon;
        if (listed is not null) icon = listed.Icon ?? await IconFor(listed.Kind, listed.Id, listed.Name);
        else
        {
            var result = await _bus.RunAsync<CaptureSourcesResult>(UiCommandNames.CaptureSources);
            var source = result.Value?.Sources.FirstOrDefault(s => s.Kind == "app" && s.Name == name);
            icon = source is null ? null : await IconFor(source.Kind, source.Id, source.Name);
        }
        if (SourceName == name && IsLive) SourceIcon = icon;
    }

    /// <summary>Shows the OS prompt for capturing other apps' audio.</summary>
    [RelayCommand]
    private async Task AllowSystemAudio()
    {
        if (await _bus.RunAsync(UiCommandNames.PermissionsRequest, new { kind = "systemAudio" }) is { } error) _onError(error);
        await RefreshSources();
    }

    /// <summary>Shows the OS prompt for input devices.</summary>
    [RelayCommand]
    private async Task AllowMicrophone()
    {
        if (await _bus.RunAsync(UiCommandNames.PermissionsRequest, new { kind = "microphone" }) is { } error) _onError(error);
        await RefreshSources();
    }

    internal async Task Start(CaptureSourceItemViewModel source)
    {
        var error = await _bus.RunAsync(UiCommandNames.CaptureStart, new { kind = source.Kind, id = source.Id });
        if (error is not null)
        {
            _onError(error);
            await RefreshSources(); // a refused permission or a vanished source changes what the picker offers
            return;
        }
        IsPickerOpen = false;
    }

    // ---------------------------------------------------------------- test-only simulated source

    /// <summary>
    /// Shows the "play a file as if it were captured" row in the picker. Off in a normal build: the app turns it on only
    /// when it is launched with <c>--simulate-source</c> or <c>STEM_SIMULATE_SOURCE=1</c>, for testing without
    /// capturing anything or raising a permission prompt.
    /// </summary>
    [ObservableProperty]
    private bool _simulateEnabled;

    /// <summary>Set by the window: shows the file picker and returns a path, or null if cancelled.</summary>
    public Func<Task<string?>>? PickFile { get; set; }

    /// <summary>Test-only: asks for a file, then plays it into a live session as if it were being captured.</summary>
    [RelayCommand]
    public async Task StartSimulated()
    {
        if (PickFile is null) return;
        var path = await PickFile();
        if (path is not null) await StartSimulated(path);
    }

    /// <summary>Test-only: plays <paramref name="path"/> into a live session as if it were being captured.</summary>
    public async Task StartSimulated(string path)
    {
        if (await _bus.RunAsync(UiCommandNames.CaptureStart, new { simulate = path }) is { } error) { _onError(error); return; }
        IsPickerOpen = false;
    }

    // ---------------------------------------------------------------- stop and rewind

    /// <summary>Stops the live session; the original sound returns, and a session that kept its stems joins the library.</summary>
    [RelayCommand]
    public async Task Stop()
    {
        var result = await _bus.RunAsync<CaptureStopInfo>(UiCommandNames.CaptureStop);
        if (!result.Ok) { _onError(result.Error!); return; }
        KeptTitle = result.Value!.Kept?.Title;
        if (_onStopped is not null) await _onStopped();
    }

    /// <summary>The title the last stopped session was saved under in the library, or null when it was not kept.</summary>
    [ObservableProperty]
    private string? _keptTitle;

    /// <summary>Jumps to the live edge and follows it again.</summary>
    [RelayCommand]
    public async Task BackToLive()
    {
        // Seeking at or past the edge follows it; the edge moves while the command travels, so ask for well past it.
        if (await _bus.RunAsync(UiCommandNames.Seek, new { seconds = FollowEdgeSeconds }) is { } error) _onError(error);
    }

    /// <summary>A position far past any live edge: seeking there follows the edge.</summary>
    public const double FollowEdgeSeconds = 1.0e7;

    private void Fill(ObservableCollection<CaptureSourceItemViewModel> target, IEnumerable<CaptureSourceInfo> sources)
    {
        target.Clear();
        foreach (var s in sources)
            target.Add(new CaptureSourceItemViewModel(s, this, s.Name == SourceName && IsLive) { Icon = _iconCache.GetValueOrDefault(s.Id) });
    }

    partial void OnTierRefusalChanged(string? value) => NotifyReady();
    partial void OnAppsUnsupportedReasonChanged(string? value) => NotifyReady();
    partial void OnInputsUnsupportedReasonChanged(string? value) => NotifyReady();

    private void NotifyReady()
    {
        OnPropertyChanged(nameof(AppsReady));
        OnPropertyChanged(nameof(InputsReady));
    }

    // ---------------------------------------------------------------- status

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DelayText), nameof(KeepStemsText), nameof(CanRewind))]
    private bool _isLive;

    /// <summary>What is captured, by its display name.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DelayText))]
    private string _sourceName = string.Empty;

    /// <summary>The session's fixed delay in seconds.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DelayText))]
    private double _delaySeconds;

    /// <summary>True while the stems are being kept in the library.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeepStemsText), nameof(CanRewind))]
    private bool _keepingStems;

    /// <summary>Seconds captured since the session started, as the player reports it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ElapsedText))]
    private double _secondsCaptured;

    /// <summary>True while playback follows the live edge; false while replaying earlier audio of a kept session.</summary>
    [ObservableProperty]
    private bool _atLiveEdge = true;

    /// <summary>Model windows that were late (played as silence where late).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLateWindows), nameof(LateText))]
    private long _lateWindows;

    /// <summary>The latest thing the capture reported (the device changed, the app quit, only silence is arriving), or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    private string? _notice;

    /// <summary>What the notice is about.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoticeIsWarning))]
    private LiveNoticeKind? _noticeKind;

    /// <summary>True until the first separated audio comes out (the delay is still filling).</summary>
    [ObservableProperty]
    private bool _isFilling;

    /// <summary>Seconds until sound, while filling.</summary>
    [ObservableProperty]
    private string _fillText = string.Empty;

    /// <summary>Fraction of the delay filled, 0 to 1.</summary>
    [ObservableProperty]
    private double _fillProgress;

    /// <summary>The seekable length of a kept session: up to the live edge, in seconds.</summary>
    [ObservableProperty]
    private double _edgeSeconds;

    /// <summary>The playhead on the session's timeline, in seconds.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BehindEdgeText))]
    private double _playheadSeconds;

    /// <summary>Playback is paused (a kept session can be paused and resumed).</summary>
    [ObservableProperty]
    private bool _isPaused;

    /// <summary>How much of the session has been captured: "1:12".</summary>
    public string ElapsedText => Format.Time(SecondsCaptured);

    /// <summary>The delay as a quiet line under the source: "Stems play 8.6 s after Safari."</summary>
    public string DelayText => UiText.Format("Live.DelayBehind", Format.Delay(DelaySeconds), SourceName);

    /// <summary>The tooltip on the delay line: it never changes during a session.</summary>
    public string DelayTip => UiText.Get("Live.DelayFixed");

    /// <summary>Shown while replaying earlier audio of a kept session: how to return to the live sound.</summary>
    public string ReplayExplain => UiText.Get("Live.ReplayExplain");

    /// <summary>Whether the session is being kept.</summary>
    public string KeepStemsText => KeepingStems ? UiText.Get("Live.KeepingStems") : UiText.Get("Live.NotKeepingStems");

    /// <summary>A kept session can be rewound and replayed.</summary>
    public bool CanRewind => IsLive && KeepingStems;

    /// <summary>Some windows were late.</summary>
    public bool HasLateWindows => LateWindows > 0;

    /// <summary>What late windows mean to the listener.</summary>
    public string LateText => UiText.Plural("Live.Late", LateWindows);

    /// <summary>A capture notice is on screen.</summary>
    public bool HasNotice => !string.IsNullOrWhiteSpace(Notice);

    /// <summary>The notice means something is wrong (the app quit, only silence arrives) rather than a change that was handled.</summary>
    public bool NoticeIsWarning => NoticeKind is LiveNoticeKind.SourceQuit or LiveNoticeKind.SilenceSuspected;

    /// <summary>While replaying: how far behind the live edge the playhead is, "0:42 behind live".</summary>
    public string BehindEdgeText => AtLiveEdge ? UiText.Get("Live.Live") : UiText.Format("Status.BehindLive", Format.Time(Math.Max(0, EdgeSeconds - PlayheadSeconds)));

    /// <summary>Takes the live part of the player state.</summary>
    public void Apply(PlayerSnapshot s) => OnFrame(s, 0);

    /// <summary>Takes the live part of the state; called on every change and every frame (the captured seconds move without a change event).</summary>
    public void OnFrame(PlayerSnapshot s, double dt)
    {
        var live = s.Mode == PlayerMode.Live ? s.Live : null;
        var wasLive = IsLive;
        IsLive = live is not null;
        if (live is null)
        {
            IsFilling = false;
            if (wasLive) { Notice = null; NoticeKind = null; LateWindows = 0; SecondsCaptured = 0; AtLiveEdge = true; }
            return;
        }

        SourceName = live.Source;
        DelaySeconds = live.DelaySeconds;
        KeepingStems = live.KeepingStems;
        SecondsCaptured = live.SecondsCaptured;
        AtLiveEdge = live.AtLiveEdge;
        LateWindows = live.LateWindows;
        Notice = UiText.CoreOrNull(live.Notice);
        NoticeKind = live.NoticeKind;
        EdgeSeconds = s.Duration;
        PlayheadSeconds = s.Position;
        IsPaused = s.Status == PlayerStatus.Paused;

        // The delay fills from the start of the session; the player says how much has been captured.
        IsFilling = s.Status != PlayerStatus.Error && live.SecondsCaptured < live.DelaySeconds;
        if (IsFilling)
        {
            FillProgress = live.DelaySeconds > 0 ? Math.Clamp(live.SecondsCaptured / live.DelaySeconds, 0, 1) : 1;
            var left = Math.Max(0, Math.Ceiling(live.DelaySeconds - live.SecondsCaptured));
            FillText = left <= 0 ? UiText.Get("Live.SoundInAMoment") : UiText.Format("Live.SoundIn", left);
        }
    }
}

/// <summary>One row in the source picker.</summary>
public sealed partial class CaptureSourceItemViewModel : ObservableObject
{
    private readonly LiveViewModel _owner;

    public CaptureSourceItemViewModel(CaptureSourceInfo info, LiveViewModel owner, bool isCurrent)
    {
        Kind = info.Kind;
        Id = info.Id;
        Name = info.Name;
        IsIdle = info.Idle;
        IsCurrent = isCurrent;
        _owner = owner;
    }

    /// <summary><c>app</c>, <c>system</c> or <c>input</c>.</summary>
    public string Kind { get; }

    public string Id { get; }

    /// <summary>What the user sees.</summary>
    public string Name { get; }

    /// <summary>The source being captured now.</summary>
    public bool IsCurrent { get; }

    /// <summary>An app that is open but not playing: choosing it waits for it to play.</summary>
    public bool IsIdle { get; }

    public bool IsApp => Kind == "app";

    /// <summary>The app's own icon, once read; null draws the plain tile (and for System and devices, their line icons).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIcon), nameof(ShowAppTile))]
    private AppIcon? _icon;

    /// <summary>The row shows the app's own icon.</summary>
    public bool HasIcon => Icon is not null;

    /// <summary>An app without an icon (yet): the plain tile.</summary>
    public bool ShowAppTile => IsApp && Icon is null;
    public bool IsSystem => Kind == "system";
    public bool IsInput => Kind == "input";

    /// <summary>What choosing it does, in a few words.</summary>
    public string Hint => Kind switch
    {
        "system" => UiText.Get("Live.HintSystem"),
        "input" => UiText.Get("Live.HintInput"),
        _ when IsIdle => UiText.Get("Live.HintAppIdle"),
        _ => UiText.Get("Live.HintApp"),
    };

    /// <summary>Starts capturing this source.</summary>
    [RelayCommand]
    private Task Start() => _owner.Start(this);
}
