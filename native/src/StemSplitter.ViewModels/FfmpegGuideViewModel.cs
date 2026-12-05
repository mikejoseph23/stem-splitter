using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StemSplitter.Core.Localization;
using StemSplitter.ViewModels.Commands;
using StemSplitter.ViewModels.Localization;

namespace StemSplitter.ViewModels;

/// <summary>
/// The small guide that opens when a song's format needs ffmpeg and ffmpeg is not installed: which kind of file, the
/// install command for this computer (from <c>doctor</c>, the same one Settings shows), and a Check again button that
/// looks for ffmpeg once more, without a restart, and opens the song when it is there.
/// </summary>
public sealed partial class FfmpegGuideViewModel : ObservableObject
{
    private readonly BusClient _bus;
    private readonly Func<string, Task> _open;
    private string? _path;

    /// <summary>Builds the guide. <paramref name="open"/> opens a song again once ffmpeg is found.</summary>
    public FfmpegGuideViewModel(BusClient bus, Func<string, Task> open)
    {
        _bus = bus;
        _open = open;
    }

    /// <summary>The guide is showing.</summary>
    [ObservableProperty]
    private bool _isOpen;

    /// <summary>"M4A files need ffmpeg to open..." for the song that failed.</summary>
    [ObservableProperty]
    private string _body = string.Empty;

    /// <summary>What to do: install with the command below, or with the system's package manager.</summary>
    [ObservableProperty]
    private string _steps = string.Empty;

    /// <summary>The install command for this computer, or null when there is none to give.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCommand))]
    private string? _installCommand;

    /// <summary>There is a command to show.</summary>
    public bool HasCommand => InstallCommand is not null;

    /// <summary>After a check that found nothing: one sentence saying so; otherwise empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNote))]
    private string _note = string.Empty;

    /// <summary>The note has something to say.</summary>
    public bool HasNote => Note.Length > 0;

    /// <summary>A check is running.</summary>
    [ObservableProperty]
    private bool _isChecking;

    /// <summary>Opens the guide for a song that could not be opened.</summary>
    public async Task Show(string path)
    {
        _path = path;
        string? format = FormatName(path);
        Body = format is null ? UiText.Get("Guide.BodyAny") : UiText.Format("Guide.Body", format);
        Note = string.Empty;
        var doctor = await _bus.RunAsync<DoctorResult>(UiCommandNames.Doctor);
        InstallCommand = doctor.Ok ? doctor.Value!.FFmpeg.FixCommand : null;
        Steps = UiText.Get(InstallCommand is null ? "Guide.StepsPackageManager" : "Guide.StepsCommand");
        IsOpen = true;
    }

    /// <summary>The file type in capitals for a sentence (<c>OGG</c>), or null when the file has no extension.</summary>
    public static string? FormatName(string path)
    {
        var extension = Path.GetExtension(path).TrimStart('.');
        return extension.Length == 0 ? null : extension.ToUpperInvariant();
    }

    /// <summary>Looks for ffmpeg again. Found: the guide closes and the song opens. Not found: says so.</summary>
    [RelayCommand]
    public async Task CheckAgain()
    {
        if (_path is null) return;
        IsChecking = true;
        try
        {
            var doctor = await _bus.RunAsync<DoctorResult>(UiCommandNames.Doctor);
            if (doctor.Ok && doctor.Value!.FFmpeg.Ok)
            {
                var path = _path;
                Close();
                await _open(path);
            }
            else Note = UiText.Get("Guide.StillMissing");
        }
        finally { IsChecking = false; }
    }

    /// <summary>Closes the guide.</summary>
    [RelayCommand]
    public void Close()
    {
        IsOpen = false;
        Note = string.Empty;
    }
}
