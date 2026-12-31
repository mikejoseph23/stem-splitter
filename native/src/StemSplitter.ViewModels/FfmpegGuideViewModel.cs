using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StemSplitter.Core.Localization;
using StemSplitter.ViewModels.Commands;
using StemSplitter.ViewModels.Localization;

namespace StemSplitter.ViewModels;

/// <summary>
/// The small guide that opens when a song's format, or an MP3 export, needs ffmpeg and ffmpeg is not installed: why, the
/// install command for this computer (from <c>doctor</c>, the same one Settings shows), and a Check again button that
/// looks for ffmpeg once more, without a restart, and opens the song (or picks MP3) when it is there.
/// </summary>
public sealed partial class FfmpegGuideViewModel : ObservableObject
{
    private readonly BusClient _bus;
    private readonly Func<string, Task> _open;
    private Func<Task>? _found;

    /// <summary>Builds the guide. <paramref name="open"/> opens a song again once ffmpeg is found.</summary>
    public FfmpegGuideViewModel(BusClient bus, Func<string, Task> open)
    {
        _bus = bus;
        _open = open;
    }

    /// <summary>The guide is showing.</summary>
    [ObservableProperty]
    private bool _isOpen;

    /// <summary>The guide is about exporting MP3 files, not about a song that could not be opened.</summary>
    [ObservableProperty]
    private bool _isForExport;

    /// <summary>"M4A files need ffmpeg to open..." for the song that failed.</summary>
    [ObservableProperty]
    private string _body = string.Empty;

    /// <summary>What to do: install with the command below, or with the system's package manager.</summary>
    [ObservableProperty]
    private string _steps = string.Empty;

    /// <summary>The install command for this computer, or null when there is none to give.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCommand), nameof(NeedsHomebrew))]
    private string? _installCommand;

    /// <summary>There is a command to show.</summary>
    public bool HasCommand => InstallCommand is not null;

    /// <summary>The command is Homebrew's, which a Mac does not come with: the guide links to it.</summary>
    public bool NeedsHomebrew => InstallCommand?.StartsWith("brew ", StringComparison.Ordinal) == true;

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
    public Task Show(string path)
    {
        string? format = FormatName(path);
        return Show(format is null ? UiText.Get("Guide.BodyAny") : UiText.Format("Guide.Body", format), forExport: false, () => _open(path));
    }

    /// <summary>Opens the guide for an MP3 export; <paramref name="found"/> runs once ffmpeg is there.</summary>
    public Task ShowForExport(Action found) =>
        Show(UiText.Get("Guide.BodyExport"), forExport: true, () => { found(); return Task.CompletedTask; });

    private async Task Show(string body, bool forExport, Func<Task> found)
    {
        _found = found;
        Body = body;
        IsForExport = forExport;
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

    /// <summary>Looks for ffmpeg again. Found: the guide closes and the song opens, or MP3 is picked. Not found: says so.</summary>
    [RelayCommand]
    public async Task CheckAgain()
    {
        if (_found is not { } found) return;
        IsChecking = true;
        try
        {
            var doctor = await _bus.RunAsync<DoctorResult>(UiCommandNames.Doctor);
            if (doctor.Ok && doctor.Value!.FFmpeg.Ok)
            {
                Close();
                await found();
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
