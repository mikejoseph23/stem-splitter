using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StemSplitter.ViewModels.Commands;
using StemSplitter.ViewModels.Display;
using StemSplitter.ViewModels.State;

namespace StemSplitter.ViewModels;

/// <summary>
/// The input strip: which device, monitoring on or off, its gain and meter. Monitoring is a direct path inside the
/// audio engine, never delayed, so a player hears themselves at once over the (possibly delayed) stems.
/// </summary>
public sealed partial class InputStripViewModel : ObservableObject, IMeterSource
{
    private readonly BusClient _bus;
    private readonly Action<string> _onError;
    private readonly LatestValueSender<double> _gain;
    private bool _applying;

    /// <remarks><c>gainInterval</c> is the shortest gap between two gain commands while the fader moves (tests pass zero).</remarks>
    public InputStripViewModel(BusClient bus, Action<string> onError, TimeSpan? gainInterval = null)
    {
        _bus = bus;
        _onError = onError;
        _gain = new LatestValueSender<double>(db => Send(new { gainDb = db }), gainInterval);
    }

    /// <summary>True while a fader move is still on its way to the player.</summary>
    public bool IsSendingGain => _gain.IsBusy;

    /// <summary>Completes when the latest fader value has been sent (tests).</summary>
    public Task GainSent => _gain.Idle;

    /// <inheritdoc />
    public float Level { get; set; }

    /// <summary>Input devices by name.</summary>
    public ObservableCollection<string> Devices { get; } = [];

    [ObservableProperty]
    private string? _device;

    [ObservableProperty]
    private bool _isMonitoring;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GainText))]
    private double _gainDb;

    /// <summary>The gain as printed.</summary>
    public string GainText => Format.Db(GainDb);

    /// <summary>Reads the input devices.</summary>
    [RelayCommand]
    public async Task RefreshDevices()
    {
        var result = await _bus.RunAsync<DevicesResult>(UiCommandNames.DevicesList, new { kind = "input" });
        if (!result.Ok) { _onError(result.Error!); return; }
        _applying = true;
        try
        {
            var keep = Device;
            Devices.Clear();
            foreach (var d in result.Value!.Devices) Devices.Add(d.Name);
            Device = keep ?? result.Value.Devices.FirstOrDefault(d => d.IsDefault)?.Name ?? Devices.FirstOrDefault();
        }
        finally { _applying = false; }
    }

    /// <summary>Turns monitoring on or off.</summary>
    [RelayCommand]
    public Task ToggleMonitor()
    {
        var on = !IsMonitoring;
        Set(() => IsMonitoring = on);
        return Send(new { device = Device, on });
    }

    /// <summary>Back to 0 dB.</summary>
    [RelayCommand]
    public void ResetGain() => GainDb = 0;

    partial void OnDeviceChanged(string? value)
    {
        if (!_applying && value is not null) _ = Send(new { device = value });
    }

    partial void OnGainDbChanged(double value)
    {
        if (!_applying) _gain.Post(FaderLaw.Snap(value));
    }

    /// <summary>Takes the monitor part of the player state.</summary>
    public void Apply(MonitorSnapshot m)
    {
        Set(() =>
        {
            IsMonitoring = m.On;
            if (!_gain.IsBusy) GainDb = m.GainDb; // a fader move still being sent is newer than the player's gain
            if (m.Device is not null)
            {
                if (!Devices.Contains(m.Device)) Devices.Add(m.Device);
                Device = m.Device;
            }
        });
    }

    private void Set(Action change)
    {
        _applying = true;
        try { change(); }
        finally { _applying = false; }
    }

    private async Task Send(object args)
    {
        if (await _bus.RunAsync(UiCommandNames.MonitorSet, args) is { } error)
        {
            _onError(error);
        }
    }
}

/// <summary>Recording the output: a record button with elapsed time, and a reveal link once it stops.</summary>
public sealed partial class RecorderViewModel : ObservableObject
{
    private readonly BusClient _bus;
    private readonly Action<string> _onError;

    public RecorderViewModel(BusClient bus, Action<string> onError)
    {
        _bus = bus;
        _onError = onError;
    }

    [ObservableProperty]
    private bool _isRecording;

    [ObservableProperty]
    private string _elapsedText = Format.Elapsed(0);

    /// <summary>The last file written, once recording stops; null while recording or before the first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLastFile), nameof(LastFileName))]
    private string? _lastFile;

    /// <summary>Why recording stopped by itself (disk full, device gone), or null.</summary>
    [ObservableProperty]
    private string? _problem;

    /// <summary>True once a recording has been stopped and its file can be shown.</summary>
    public bool HasLastFile => LastFile is not null;

    /// <summary>The file name alone.</summary>
    public string? LastFileName => LastFile is null ? null : Path.GetFileName(LastFile);

    /// <summary>The reveal link's words, named after the OS's file manager.</summary>
    public string RevealLabel { get; } = Localization.UiText.Get(OperatingSystem.IsMacOS() ? "Recorder.RevealMac" : OperatingSystem.IsWindows() ? "Recorder.RevealWindows" : "Recorder.RevealOther");

    /// <summary>Starts or stops recording.</summary>
    [RelayCommand]
    public async Task Toggle()
    {
        var command = IsRecording ? UiCommandNames.RecordStop : UiCommandNames.RecordStart;
        var result = await _bus.RunAsync<RecordResult>(command);
        if (!result.Ok) _onError(result.Error!);
    }

    /// <summary>Shows the last recording in the file manager.</summary>
    [RelayCommand]
    private async Task Reveal()
    {
        if (LastFile is null) return;
        if (await _bus.RunAsync(UiCommandNames.ShellReveal, new { path = LastFile }) is { } error) _onError(error);
    }

    /// <summary>Takes the recording part of the player state.</summary>
    public void Apply(RecordingSnapshot r)
    {
        IsRecording = r.Active;
        ElapsedText = Format.Elapsed(r.Seconds);
        LastFile = r.Active ? null : r.Path;
        Problem = Localization.UiText.CoreOrNull(r.Error);
    }
}
