using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StemSplitter.ViewModels.Commands;
using StemSplitter.ViewModels.Display;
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

    public LiveViewModel(BusClient bus, Action<string> onError)
    {
        _bus = bus;
        _onError = onError;
    }

    // ---------------------------------------------------------------- picker

    [ObservableProperty]
    private bool _isPickerOpen;

    /// <summary>Audible apps.</summary>
    public ObservableCollection<CaptureSourceItemViewModel> Apps { get; } = [];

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
    public string SystemAudioDeniedText =>
        "Stem Splitter is not allowed to capture audio. Open System Settings, Privacy & Security, Screen & System Audio Recording, and turn on Stem Splitter.";

    /// <summary>What to say when the microphone was refused.</summary>
    public string MicrophoneDeniedText =>
        "Stem Splitter is not allowed to use input devices. Open System Settings, Privacy & Security, Microphone, and turn on Stem Splitter.";

    /// <summary>Opens the picker and reads what can be captured.</summary>
    [RelayCommand]
    public async Task OpenPicker()
    {
        IsPickerOpen = true;
        await RefreshSources();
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
        AppsUnsupportedReason = r.App.Supported && r.System.Supported ? null : r.App.Reason ?? r.System.Reason ?? "Capturing other apps does not work on this computer.";
        InputsUnsupportedReason = r.Input.Supported ? null : r.Input.Reason ?? "Capturing from an input device does not work on this computer.";
        SystemAudioNeedsAsking = r.SystemAudioPermission is "notDetermined" or "unknown";
        SystemAudioDenied = r.SystemAudioPermission == "denied";
        MicrophoneNeedsAsking = r.MicrophonePermission is "notDetermined" or "unknown";
        MicrophoneDenied = r.MicrophonePermission == "denied";

        Fill(Apps, r.Sources.Where(s => s.Kind == "app"));
        Fill(SystemSources, r.Sources.Where(s => s.Kind == "system"));
        Fill(Inputs, r.Sources.Where(s => s.Kind == "input"));
        OnPropertyChanged(nameof(AppsReady));
        OnPropertyChanged(nameof(InputsReady));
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
        if (error is not null) { _onError(error); return; }
        IsPickerOpen = false;
    }

    /// <summary>Stops the live session; the original sound returns.</summary>
    [RelayCommand]
    public async Task Stop()
    {
        if (await _bus.RunAsync(UiCommandNames.CaptureStop) is { } error) _onError(error);
    }

    private void Fill(ObservableCollection<CaptureSourceItemViewModel> target, IEnumerable<CaptureSourceInfo> sources)
    {
        target.Clear();
        foreach (var s in sources) target.Add(new CaptureSourceItemViewModel(s, this, s.Name == SourceName && IsLive));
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
    [NotifyPropertyChangedFor(nameof(DelayText), nameof(KeepStemsText))]
    private bool _isLive;

    /// <summary>What is captured, by its display name.</summary>
    [ObservableProperty]
    private string _sourceName = string.Empty;

    /// <summary>The session's fixed delay in seconds.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DelayText), nameof(DelayNumber))]
    private double _delaySeconds;

    /// <summary>True while the stems are being kept in the library.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeepStemsText))]
    private bool _keepingStems;

    /// <summary>True until the first separated audio comes out (the delay is still filling).</summary>
    [ObservableProperty]
    private bool _isFilling;

    /// <summary>Seconds until sound, while filling.</summary>
    [ObservableProperty]
    private string _fillText = string.Empty;

    /// <summary>Fraction of the delay filled, 0 to 1.</summary>
    [ObservableProperty]
    private double _fillProgress;

    /// <summary>Seconds of separated audio played so far in this session.</summary>
    [ObservableProperty]
    private string _elapsedText = "0:00";

    /// <summary>The delay as a big number: "8.6".</summary>
    public string DelayNumber => DelaySeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The delay in plain words.</summary>
    public string DelayText => $"{Format.Seconds(DelaySeconds)} behind {SourceName}";

    /// <summary>Whether the session is being kept.</summary>
    public string KeepStemsText => KeepingStems ? "Keeping stems" : "Not keeping stems";

    private double _filled;

    /// <summary>Takes the live part of the player state.</summary>
    public void Apply(PlayerSnapshot s)
    {
        var wasLive = IsLive;
        IsLive = s.Mode == PlayerMode.Live && s.Live is not null;
        if (IsLive && !wasLive) _filled = 0;
        if (s.Live is { } live)
        {
            SourceName = live.Source;
            DelaySeconds = live.DelaySeconds;
            KeepingStems = live.KeepingStems;
        }
        OnFrame(s, 0);
    }

    /// <summary>The parts that move every frame. <paramref name="dt"/> is the time since the last frame.</summary>
    public void OnFrame(PlayerSnapshot s, double dt)
    {
        if (s.Live is null) { IsFilling = false; return; }
        IsFilling = s.Status == PlayerStatus.Buffering && s.Position <= 0;
        if (IsFilling)
        {
            // The delay fills at real time from the start of the session; the snapshot has no field for it.
            _filled += dt;
            FillProgress = DelaySeconds > 0 ? Math.Clamp(_filled / DelaySeconds, 0, 1) : 1;
            var left = Math.Max(0, Math.Ceiling(DelaySeconds - _filled));
            FillText = left <= 0 ? "Sound in a moment" : $"Sound in {left:0} s";
        }
        ElapsedText = Format.Time(s.Position);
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

    public bool IsApp => Kind == "app";
    public bool IsSystem => Kind == "system";
    public bool IsInput => Kind == "input";

    /// <summary>What choosing it does, in a few words.</summary>
    public string Hint => Kind switch
    {
        "system" => "Everything this computer plays",
        "input" => "An instrument or microphone",
        _ => "Only this app",
    };

    /// <summary>Starts capturing this source.</summary>
    [RelayCommand]
    private Task Start() => _owner.Start(this);
}
