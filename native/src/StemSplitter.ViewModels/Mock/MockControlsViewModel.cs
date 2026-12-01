using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StemSplitter.ViewModels.State;

namespace StemSplitter.ViewModels.Mock;

/// <summary>
/// The "Mock" menu shown only with <c>--mock</c>: switches that change the pretend world so every surface (CPU tier,
/// missing <c>ffmpeg</c>, an unreadable file, permission states, unsupported capture) can be reached by hand.
/// </summary>
public sealed partial class MockControlsViewModel : ObservableObject
{
    private readonly MockScenario _scenario;
    private readonly Func<Task> _recheck;

    public MockControlsViewModel(MockScenario scenario, Func<Task> recheck)
    {
        _scenario = scenario;
        _recheck = recheck;
        _cpuTier = scenario.Tier == HardwareTier.Cpu;
        _slowSeparation = scenario.SeparationSpeed < 1;
        _ffmpegMissing = scenario.FFmpegMissing;
        _modelMissing = scenario.ModelMissing;
        _captureUnsupported = scenario.CaptureUnsupportedReason is not null;
    }

    [ObservableProperty]
    private bool _cpuTier;

    [ObservableProperty]
    private bool _slowSeparation;

    [ObservableProperty]
    private bool _ffmpegMissing;

    [ObservableProperty]
    private bool _modelMissing;

    [ObservableProperty]
    private bool _captureUnsupported;

    /// <summary>The permission states the menu cycles through.</summary>
    public IReadOnlyList<string> PermissionStates { get; } = ["granted", "notDetermined", "denied"];

    public string SystemAudioPermission
    {
        get => _scenario.SystemAudioPermission;
        set { _scenario.SystemAudioPermission = value; OnPropertyChanged(); }
    }

    public string MicrophonePermission
    {
        get => _scenario.MicrophonePermission;
        set { _scenario.MicrophonePermission = value; OnPropertyChanged(); }
    }

    partial void OnCpuTierChanged(bool value) { _scenario.Tier = value ? HardwareTier.Cpu : HardwareTier.Gpu; _ = _recheck(); }
    partial void OnSlowSeparationChanged(bool value) => _scenario.SeparationSpeed = value ? 0.6 : 24;
    partial void OnFfmpegMissingChanged(bool value) { _scenario.FFmpegMissing = value; _ = _recheck(); }
    partial void OnModelMissingChanged(bool value) { _scenario.ModelMissing = value; _ = _recheck(); }

    partial void OnCaptureUnsupportedChanged(bool value) => _scenario.CaptureUnsupportedReason = value
        ? "Capturing another app's sound needs macOS 14.2 or later; this Mac runs an older version."
        : null;

    /// <summary>Makes the next opened file fail as an unreadable one would.</summary>
    [RelayCommand]
    private void FailNextLoad() => _scenario.FailNextLoad = true;
}
