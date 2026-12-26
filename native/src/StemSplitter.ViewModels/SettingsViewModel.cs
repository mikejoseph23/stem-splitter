using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StemSplitter.Core.Localization;
using StemSplitter.ViewModels.Commands;
using StemSplitter.ViewModels.Localization;
using StemSplitter.ViewModels.State;

namespace StemSplitter.ViewModels;

/// <summary>
/// First run and Settings share one sheet, grouped into four panes (<see cref="SettingsPane"/>): General (language,
/// updates), Audio (devices), Live audio (keep live stems) and Model and songs (the tier in one sentence, the model, the
/// decoder and <c>ffmpeg</c>, each check beside the thing it checks). There is no delay setting and no tier setting: both
/// are measured. Every choice saves at once, so the sheet has no Done button; the first run's Start is the exception.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly BusClient _bus;
    private readonly Action<string> _onError;
    private bool _applying;

    public SettingsViewModel(BusClient bus, Action<string> onError, IUiDispatcher? dispatcher = null)
    {
        _bus = bus;
        _onError = onError;
        ModelSetup = new ModelSetupViewModel(bus, dispatcher ?? new ImmediateDispatcher(), onError, () => IsOpen);
        ModelSetup.Finished += () => _ = Check();
        Sharing = new SharingViewModel(bus, onError);
        Sharing.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SharingViewModel.IsShown)) OnPropertyChanged(nameof(ShowsSharing)); };
    }

    #region Model (D8)

    /// <summary>The model setup: the consent step, its progress, and once installed the model, its source and a rebuild.</summary>
    public ModelSetupViewModel ModelSetup { get; }

    #endregion

    /// <summary>"Shared songs" on Model and songs: sharing with Play Music Online.</summary>
    public SharingViewModel Sharing { get; }

    [ObservableProperty]
    private bool _isOpen;

    /// <summary>The first launch: the sheet greets, and its button says "Start".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Heading), nameof(DoneText), nameof(PaneHeading), nameof(ShowsSharing))]
    private bool _isFirstRun;

    /// <summary>The first launch doesn't bring sharing up; there is enough to do in that sheet.</summary>
    public bool ShowsSharing => !IsFirstRun && Sharing.IsShown;

    // ---------------------------------------------------------------- panes

    /// <summary>The sidebar, in order: General, Audio, Live audio, Model and songs.</summary>
    public IReadOnlyList<SettingsPaneItem> Panes { get; } =
    [
        new(SettingsPane.General, UiText.Get("Settings.PaneGeneral"), "IconSliders"),
        new(SettingsPane.Audio, UiText.Get("Settings.PaneAudio"), "IconSpeaker"),
        new(SettingsPane.LiveAudio, UiText.Get("Settings.PaneLiveAudio"), "IconLive"),
        new(SettingsPane.ModelAndSongs, UiText.Get("Settings.PaneModel"), "IconLibrary"),
    ];

    /// <summary>The pane on show.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PaneHeading), nameof(IsGeneralPane), nameof(IsAudioPane), nameof(IsLiveAudioPane), nameof(IsModelPane))]
    private SettingsPane _pane = SettingsPane.General;

    public bool IsGeneralPane => Pane == SettingsPane.General;
    public bool IsAudioPane => Pane == SettingsPane.Audio;
    public bool IsLiveAudioPane => Pane == SettingsPane.LiveAudio;
    public bool IsModelPane => Pane == SettingsPane.ModelAndSongs;

    /// <summary>Over the pane: its name, or the greeting on the first launch.</summary>
    public string PaneHeading => IsFirstRun ? UiText.Get("Settings.Welcome") : Panes.First(p => p.Pane == Pane).Title;

    partial void OnPaneChanged(SettingsPane value)
    {
        foreach (var item in Panes) item.IsSelected = item.Pane == value;
    }

    /// <summary>Shows a pane (the sidebar).</summary>
    [RelayCommand]
    public void ShowPane(SettingsPane pane) => Pane = pane;

    /// <summary>The audio check failed, so its sentence shows on the Audio pane (a healthy output says nothing).</summary>
    public bool HasAudioProblem => Audio is { Ok: false };

    /// <summary>True while the checks run.</summary>
    [ObservableProperty]
    private bool _isChecking;

    /// <summary>What the sheet says while it checks: a plain default, or the host's start-up step on the first launch.</summary>
    [ObservableProperty]
    private string _checkingText = DefaultCheckingText;

    /// <summary>The sentence shown while the checks run.</summary>
    public static string DefaultCheckingText => UiText.Get("Settings.Checking");

    private HardwareTier _tier;

    /// <summary>The measured tier. Read-only: the tier is measured, never chosen.</summary>
    public HardwareTier Tier
    {
        get => _tier;
        private set
        {
            if (!SetProperty(ref _tier, value)) return;
            OnPropertyChanged(nameof(IsGpuTier));
            OnPropertyChanged(nameof(IsCpuTier));
        }
    }

    /// <summary>The tier has been measured and is the GPU tier.</summary>
    public bool IsGpuTier => !string.IsNullOrEmpty(TierSentence) && Tier == HardwareTier.Gpu;

    /// <summary>The tier has been measured and is the CPU tier.</summary>
    public bool IsCpuTier => !string.IsNullOrEmpty(TierSentence) && Tier == HardwareTier.Cpu;

    /// <summary>The model check failed, so the install button shows.</summary>
    public bool ModelMissing => Model is { Ok: false };

    /// <summary>The tier result in one sentence.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGpuTier), nameof(IsCpuTier))]
    private string _tierSentence = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModelMissing))]
    private DoctorCheck? _model;

    [ObservableProperty]
    private DoctorCheck? _ffmpeg;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAudioProblem))]
    private DoctorCheck? _audio;

    /// <summary>The model id, for the install button.</summary>
    [ObservableProperty]
    private string _modelId = "htdemucs";

    /// <summary>Keep the stems of live sessions in the library (default off).</summary>
    [ObservableProperty]
    private bool _keepLiveStems;

    public ObservableCollection<string> OutputDevices { get; } = [];

    public ObservableCollection<string> InputDevices { get; } = [];

    [ObservableProperty]
    private string? _outputDevice;

    [ObservableProperty]
    private string? _inputDevice;

    /// <summary>Over the sidebar: "Settings", also on the first launch (the greeting goes over the pane).</summary>
    public string SidebarHeading => UiText.Get("Settings.Heading");

    public string Heading => IsFirstRun ? UiText.Get("Settings.Welcome") : UiText.Get("Settings.Heading");

    public string DoneText => IsFirstRun ? UiText.Get("Settings.Start") : UiText.Get("Settings.Done");

    // ---------------------------------------------------------------- apps that may ask for splits

    /// <summary>The apps the person has allowed; the section is only there while there is one.</summary>
    public ObservableCollection<AllowedAppViewModel> AllowedApps { get; } = [];

    /// <summary>There is an allowed app.</summary>
    [ObservableProperty]
    private bool _hasAllowedApps;

    /// <summary>Reads the allowed apps again: when the sheet opens, and when an answer was given or taken away while it is open.</summary>
    public async Task RefreshApps()
    {
        var result = await _bus.RunAsync<AppsListResult>(UiCommandNames.AppsList);
        if (!result.Ok) { _onError(result.Error!); return; }
        var allowed = result.Value!.Apps;
        // Rows that still hold stay as they are, so the focus does too. An app removed here says so until the sheet closes,
        // unless it was allowed again meanwhile.
        foreach (var row in AllowedApps.Where(r => r.IsRemoved ? allowed.Any(a => a.Id == r.Id) && !_removing.Contains(r.Id) : !allowed.Contains(r.App)).ToList()) AllowedApps.Remove(row);
        foreach (var app in allowed)
            if (AllowedApps.All(r => r.Id != app.Id)) AllowedApps.Add(new AllowedAppViewModel(app, RemoveApp));
        HasAllowedApps = AllowedApps.Count > 0;
    }

    private readonly HashSet<string> _removing = [];

    private async Task RemoveApp(AllowedAppViewModel app)
    {
        app.MarkRemoved(Sharing.IsOn); // first: the list is read again while the command still runs
        _removing.Add(app.Id);
        if (await _bus.RunAsync(UiCommandNames.AppsRemove, new { id = app.Id }) is { } error)
        {
            app.Undo();
            _onError(error);
        }
        _removing.Remove(app.Id);
        await RefreshApps();
    }

    // ---------------------------------------------------------------- language

    /// <summary>
    /// The language menu: following the system, then each language by its own name; the pseudo-locale only for developers
    /// (<c>STEM_DEVELOPER=1</c>, or when it is already chosen or in use).
    /// </summary>
    public IReadOnlyList<LanguageChoice> Languages { get; } = BuildLanguages();

    /// <summary>The language chosen in Settings. Saved at once; the window uses it from the next launch.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LanguageRestartNeeded))]
    private LanguageChoice? _selectedLanguage;

    /// <summary>The choice differs from the language this launch shows, so the sheet asks for a restart.</summary>
    public bool LanguageRestartNeeded => SelectedLanguage is { } chosen && _languageAtStart is not null && chosen.Code != _languageAtStart;

    private string? _languageAtStart;

    private static IReadOnlyList<LanguageChoice> BuildLanguages()
    {
        var list = new List<LanguageChoice> { new(UiLanguages.System, UiText.Get("Settings.LanguageSystem")) };
        list.AddRange(UiLanguages.All.Select(l => new LanguageChoice(l.Code, l.NativeName)));
        if (Environment.GetEnvironmentVariable("STEM_DEVELOPER") == "1" || PseudoLocale.Is(CultureInfo.CurrentUICulture))
            list.Add(new LanguageChoice(UiLanguages.Pseudo.Code, UiLanguages.Pseudo.NativeName));
        return list;
    }

    private LanguageChoice ChoiceFor(string? code)
    {
        var found = Languages.FirstOrDefault(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase));
        if (found is not null) return found;
        return Languages[0];
    }

    partial void OnSelectedLanguageChanged(LanguageChoice? value)
    {
        if (!_applying && value is not null) _ = Save(new { language = value.Code });
    }

    /// <summary>True when every check that matters passed (ffmpeg only counts when the app cannot do without it).</summary>
    public bool AllGood => Model?.Ok == true && (Ffmpeg?.Ok == true || Ffmpeg?.Optional == true);

    // ---------------------------------------------------------------- decoder

    /// <summary>The decoder menu: Automatic, Built-in only, ffmpeg only.</summary>
    public IReadOnlyList<DecoderChoice> Decoders { get; } =
    [
        new("auto", UiText.Get("Settings.DecoderAuto")),
        new("builtin", UiText.Get("Settings.DecoderBuiltIn")),
        new("ffmpeg", UiText.Get("Settings.DecoderFfmpeg")),
    ];

    /// <summary>The decoder chosen in Settings. Saved at once; the next song uses it.</summary>
    [ObservableProperty]
    private DecoderChoice? _selectedDecoder;

    /// <summary>What <c>doctor</c> says about decoding: which decoder is in use and what the built-in one reads here.</summary>
    [ObservableProperty]
    private DoctorCheck? _decoder;

    partial void OnSelectedDecoderChanged(DecoderChoice? value)
    {
        if (!_applying && value is not null) _ = SaveDecoder(value.Code);
    }

    private async Task SaveDecoder(string code)
    {
        await Save(new { decoder = code });
        // The ffmpeg row and the decoder line depend on the choice; refresh just those, without the sheet's checking state.
        var doctor = await _bus.RunAsync<DoctorResult>(UiCommandNames.Doctor);
        if (!doctor.Ok) return;
        Ffmpeg = doctor.Value!.FFmpeg;
        Decoder = doctor.Value.Decoder;
        OnPropertyChanged(nameof(AllGood));
    }

    /// <summary>Opens the sheet on General and runs the checks.</summary>
    [RelayCommand]
    public Task Open() => OpenAt(SettingsPane.General);

    /// <summary>Opens the sheet on a pane (the device line opens it on Audio) and runs the checks.</summary>
    public async Task OpenAt(SettingsPane pane)
    {
        Pane = pane;
        IsOpen = true;
        var apps = RefreshApps();
        var sharing = Sharing.Open();
        await Check();
        await apps;
        await sharing;
    }

    /// <summary>
    /// Opens the first-run sheet at once, in its checking state, while the host is still starting (the model loads and the
    /// machine is measured, which takes a few seconds on the very first launch). <see cref="OpenFirstRun"/> fills it in
    /// when the host is ready.
    /// </summary>
    public void BeginFirstRun(string text)
    {
        IsFirstRun = true;
        Pane = SettingsPane.ModelAndSongs;
        IsOpen = true;
        CheckingText = text;
        IsChecking = true;
    }

    /// <summary>Opens the sheet as the first-run greeting, on Model and songs (where the model is set up).</summary>
    public Task OpenFirstRun()
    {
        IsFirstRun = true;
        return OpenAt(SettingsPane.ModelAndSongs);
    }

    /// <summary>Closes the sheet; the first time, also records that the greeting was seen.</summary>
    [RelayCommand]
    public async Task Close()
    {
        IsOpen = false;
        foreach (var row in AllowedApps.Where(r => r.IsRemoved).ToList()) AllowedApps.Remove(row);
        HasAllowedApps = AllowedApps.Count > 0;
        Sharing.CancelCommand.Execute(null);
        if (IsFirstRun)
        {
            IsFirstRun = false;
            if (await _bus.RunAsync(UiCommandNames.SettingsSet, new { firstRunDone = true }) is { } error) _onError(error);
        }
    }

    /// <summary>Runs <c>doctor</c> and reads settings and devices.</summary>
    [RelayCommand]
    public async Task Check()
    {
        CheckingText = DefaultCheckingText;
        IsChecking = true;
        try
        {
            var doctor = await _bus.RunAsync<DoctorResult>(UiCommandNames.Doctor);
            if (!doctor.Ok) { _onError(doctor.Error!); return; }
            var d = doctor.Value!;
            Tier = d.Tier;
            TierSentence = d.TierSentence;
            Model = d.Model;
            Ffmpeg = d.FFmpeg;
            Decoder = d.Decoder;
            Audio = d.Audio;
            ModelId = d.ModelId;
            OnPropertyChanged(nameof(AllGood));
            await ModelSetup.Refresh(d.Model, d.Engine);

            var settings = await _bus.RunAsync<UiSettings>(UiCommandNames.SettingsGet);
            var outputs = await _bus.RunAsync<DevicesResult>(UiCommandNames.DevicesList, new { kind = "output" });
            var inputs = await _bus.RunAsync<DevicesResult>(UiCommandNames.DevicesList, new { kind = "input" });
            _applying = true;
            try
            {
                if (settings.Ok) KeepLiveStems = settings.Value!.KeepLiveStems;
                if (settings.Ok) SelectedDecoder = Decoders.FirstOrDefault(x => x.Code == (settings.Value!.Decoder ?? "auto")) ?? Decoders[0];
                if (settings.Ok)
                {
                    var language = ChoiceFor(settings.Value!.Language ?? UiLanguages.System);
                    _languageAtStart ??= language.Code;
                    SelectedLanguage = language;
                }
                Fill(OutputDevices, outputs.Value?.Devices);
                Fill(InputDevices, inputs.Value?.Devices);
                OutputDevice = settings.Value?.OutputDevice ?? outputs.Value?.Devices.FirstOrDefault(x => x.IsDefault)?.Name;
                InputDevice = settings.Value?.InputDevice ?? inputs.Value?.Devices.FirstOrDefault(x => x.IsDefault)?.Name;
            }
            finally { _applying = false; }
        }
        finally
        {
            IsChecking = false;
        }
    }

    partial void OnKeepLiveStemsChanged(bool value)
    {
        if (!_applying) _ = Save(new { keepLiveStems = value });
    }

    partial void OnOutputDeviceChanged(string? value)
    {
        if (!_applying && value is not null) _ = Save(new { outputDevice = value });
    }

    partial void OnInputDeviceChanged(string? value)
    {
        if (!_applying && value is not null) _ = Save(new { inputDevice = value });
    }

    private async Task Save(object args)
    {
        if (await _bus.RunAsync(UiCommandNames.SettingsSet, args) is { } error) _onError(error);
    }

    private static void Fill(ObservableCollection<string> target, IReadOnlyList<DeviceInfo>? devices)
    {
        target.Clear();
        foreach (var d in devices ?? []) target.Add(d.Name);
    }
}

/// <summary>The panes of the Settings sheet, in sidebar order.</summary>
public enum SettingsPane
{
    /// <summary>Language and updates.</summary>
    General,

    /// <summary>The output and input devices.</summary>
    Audio,

    /// <summary>Keep live stems.</summary>
    LiveAudio,

    /// <summary>The measured speed, the model, the decoder and ffmpeg.</summary>
    ModelAndSongs,
}

/// <summary>One entry in the Settings sidebar.</summary>
/// <param name="pane">The pane it shows.</param>
/// <param name="title">Its name.</param>
/// <param name="icon">The resource key of its line icon.</param>
public sealed partial class SettingsPaneItem(SettingsPane pane, string title, string icon) : ObservableObject
{
    public SettingsPane Pane { get; } = pane;

    public string Title { get; } = title;

    /// <summary>The resource key of its line icon.</summary>
    public string Icon { get; } = icon;

    /// <summary>The pane on show.</summary>
    [ObservableProperty]
    private bool _isSelected = pane == SettingsPane.General;
}

/// <summary>One entry in the Settings decoder menu.</summary>
/// <param name="Code">The setting's value: <c>auto</c>, <c>builtin</c> or <c>ffmpeg</c>.</param>
/// <param name="Name">What the menu shows.</param>
public sealed record DecoderChoice(string Code, string Name)
{
    public override string ToString() => Name;
}

/// <summary>One entry in the Settings language menu.</summary>
/// <param name="Code">The setting's value: a language code, <c>system</c>, or the pseudo-locale.</param>
/// <param name="Name">What the menu shows: the language's own name.</param>
public sealed record LanguageChoice(string Code, string Name)
{
    public override string ToString() => Name;
}

/// <summary>One app in Settings, "Apps that can split songs".</summary>
public sealed partial class AllowedAppViewModel(AllowedAppInfo app, Func<AllowedAppViewModel, Task> remove) : ObservableObject
{
    private bool _stillShared;

    /// <summary>What the list said about it.</summary>
    internal AllowedAppInfo App => app;

    /// <summary>The permission was taken away a moment ago. The row stays, without its button, and says what that means.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private bool _isRemoved;

    /// <summary>When it was allowed, or that it isn't any more.</summary>
    public string StatusText => !IsRemoved ? AllowedText : UiText.Get(_stillShared ? "Settings.AppRemovedShared" : "Settings.AppRemoved");

    internal void MarkRemoved(bool stillShared)
    {
        _stillShared = stillShared;
        IsRemoved = true;
    }

    internal void Undo() => IsRemoved = false;

    internal string Id => app.Id;

    /// <summary>Its name.</summary>
    public string Name => app.Name;

    /// <summary>"Allowed on 25 Dec 2026".</summary>
    public string AllowedText => UiText.Format("Settings.AppAllowedOn", Display.Format.Day(app.Allowed));

    /// <summary>The button's accessibility name: "Remove Play Music Online".</summary>
    public string RemoveName => UiText.Format("Settings.RemoveAppName", Name);

    /// <summary>Takes the permission away at once, without a second question.</summary>
    [RelayCommand]
    private Task Remove() => remove(this);
}
