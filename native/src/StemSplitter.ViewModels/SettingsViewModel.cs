using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StemSplitter.ViewModels.Commands;
using StemSplitter.ViewModels.State;

namespace StemSplitter.ViewModels;

/// <summary>
/// First run and Settings share one sheet: the tier in one sentence, the model and <c>ffmpeg</c> checks with what to do
/// when one is missing, the keep-live-stems switch, and the device choices. There is no delay setting and no tier
/// setting: both are measured.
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
    }

    #region Model (D8)

    /// <summary>The model setup: the consent step, its progress, and once installed the model, its source and a rebuild.</summary>
    public ModelSetupViewModel ModelSetup { get; }

    #endregion

    [ObservableProperty]
    private bool _isOpen;

    /// <summary>The first launch: the sheet greets, and its button says "Start".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Heading), nameof(DoneText))]
    private bool _isFirstRun;

    /// <summary>True while the checks run.</summary>
    [ObservableProperty]
    private bool _isChecking;

    /// <summary>What the sheet says while it checks: a plain default, or the host's start-up step on the first launch.</summary>
    [ObservableProperty]
    private string _checkingText = DefaultCheckingText;

    /// <summary>The sentence shown while the checks run.</summary>
    public const string DefaultCheckingText = "Checking this computer";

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

    public string Heading => IsFirstRun ? "Welcome to Stem Splitter" : "Settings";

    public string DoneText => IsFirstRun ? "Start" : "Done";

    /// <summary>True when every check passed.</summary>
    public bool AllGood => Model?.Ok == true && Ffmpeg?.Ok == true;

    /// <summary>Opens the sheet and runs the checks.</summary>
    [RelayCommand]
    public async Task Open()
    {
        IsOpen = true;
        await Check();
    }

    /// <summary>
    /// Opens the first-run sheet at once, in its checking state, while the host is still starting (the model loads and the
    /// machine is measured, which takes a few seconds on the very first launch). <see cref="OpenFirstRun"/> fills it in
    /// when the host is ready.
    /// </summary>
    public void BeginFirstRun(string text)
    {
        IsFirstRun = true;
        IsOpen = true;
        CheckingText = text;
        IsChecking = true;
    }

    /// <summary>Opens the sheet as the first-run greeting.</summary>
    public Task OpenFirstRun()
    {
        IsFirstRun = true;
        return Open();
    }

    /// <summary>Closes the sheet; the first time, also records that the greeting was seen.</summary>
    [RelayCommand]
    public async Task Close()
    {
        IsOpen = false;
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
