using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Platform;
using StemSplitter.ViewModels.Commands;
using StemSplitter.ViewModels.Display;
using StemSplitter.ViewModels.Localization;
using StemSplitter.ViewModels.State;

namespace StemSplitter.ViewModels;

/// <summary>
/// The Export stems sheet (File > Export Stems…, and a song's menu in the library): the format (WAV, M4A where the OS
/// has an AAC encoder, or MP3 through the user's ffmpeg), separate files or one mixed file, which stems, the folder, and a size estimate. It writes the plain
/// separated stems through the <c>export</c> command; faders, mutes, speed and transpose are not applied. When it is done it offers to show the files.
/// </summary>
public sealed partial class ExportViewModel : ObservableObject
{
    private readonly BusClient _bus;
    private readonly Action<string> _onError;
    private readonly Capability _m4a;
    private readonly int _m4aBitsPerSecond;
    private TrackInfo? _track;
    private CancellationTokenSource? _running;

    /// <param name="bus">The command bus.</param>
    /// <param name="onError">Shows a sentence to the user.</param>
    /// <param name="m4a">Whether the OS can write M4A here; when not, the M4A choice is disabled and says why.</param>
    /// <param name="m4aBitsPerSecond">The AAC bitrate the OS encoder writes, for the estimate.</param>
    /// <param name="defaultFolder">Where exports go until the user picks another folder (the app's Music folder).</param>
    public ExportViewModel(BusClient bus, Action<string> onError, Capability m4a, int m4aBitsPerSecond, string defaultFolder)
    {
        _bus = bus;
        _onError = onError;
        _m4a = m4a;
        _m4aBitsPerSecond = m4aBitsPerSecond;
        _folder = defaultFolder;
    }

    /// <summary>Set by the view: shows the OS folder picker (starting at the given folder) and returns a folder, or null if cancelled.</summary>
    public Func<string, Task<string?>>? PickFolder { get; set; }

    /// <summary>Set by the window: shows the ffmpeg guide, and runs the given action once ffmpeg is found.</summary>
    public Func<Action, Task>? ShowFfmpegGuide { get; set; }

    [ObservableProperty]
    private bool _isOpen;

    /// <summary>The song's title, under the sheet's heading.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FolderDisplay))]
    private string _title = string.Empty;

    // ---------------------------------------------------------------- format

    /// <summary>The format chosen: WAV by default.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWav), nameof(IsM4a), nameof(IsMp3), nameof(FormatNote), nameof(SizeText), nameof(MixedName), nameof(MixedNameEnding))]
    private ExportFormat _format = ExportFormat.Wav;

    public bool IsWav => Format == ExportFormat.Wav;

    public bool IsM4a => Format == ExportFormat.M4a;

    public bool IsMp3 => Format == ExportFormat.Mp3;

    /// <summary>M4A can be chosen (the OS has an AAC encoder).</summary>
    public bool CanChooseM4a => _m4a.Supported;

    /// <summary>The M4A choice's tooltip: what it is, or why it cannot be chosen here.</summary>
    public string M4aTip => _m4a.Supported ? UiText.Format("Export.M4aTip", Kbps) : UiText.Core(_m4a.Reason ?? string.Empty);

    /// <summary>The MP3 choice's tooltip: what it is, and that it needs ffmpeg.</summary>
    public string Mp3Tip => UiText.Format("Export.Mp3Tip", Mp3Kbps);

    /// <summary>Under the format: what it means.</summary>
    public string FormatNote => Format switch
    {
        ExportFormat.M4a => UiText.Format("Export.M4aNote", Kbps),
        ExportFormat.Mp3 => UiText.Format("Export.Mp3Note", Mp3Kbps),
        _ => UiText.Format("Export.WavNote", SampleRateText),
    };

    private int Kbps => _m4aBitsPerSecond / 1000;

    private const int Mp3Kbps = ExportFormats.Mp3BitsPerSecond / 1000;

    private int _formatClicks;

    private string SampleRateText => ((_track?.SampleRate ?? 44100) / 1000.0).ToString("0.#", CultureInfo.CurrentCulture);

    /// <summary>
    /// Picks WAV, M4A or MP3 (the format buttons). M4A only where it can be written; MP3 looks for ffmpeg first, and
    /// without it opens the ffmpeg guide, which picks MP3 once ffmpeg is there.
    /// </summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    public async Task ChooseFormat(string? name)
    {
        var click = ++_formatClicks;
        if (name == "mp3")
        {
            if (IsMp3) return;
            var doctor = await _bus.RunAsync<DoctorResult>(UiCommandNames.Doctor);
            // Another format, a closed sheet or a started export meanwhile: this click no longer counts.
            if (click != _formatClicks || !IsOpen || IsExporting) return;
            if (!doctor.Ok) _onError(doctor.Error!);
            else if (doctor.Value!.FFmpeg.Ok) Format = ExportFormat.Mp3;
            else if (ShowFfmpegGuide is not null) await ShowFfmpegGuide(() => Format = ExportFormat.Mp3);
            return;
        }
        if (name == "m4a" && !_m4a.Supported) return;
        Format = name == "m4a" ? ExportFormat.M4a : ExportFormat.Wav;
    }

    // ---------------------------------------------------------------- separate files or one mixed file

    /// <summary>The chosen stems go into one mixed file. False, a file for each stem, every time the sheet opens.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSeparate), nameof(FilesNote), nameof(SizeText), nameof(MixedName), nameof(MixedNameStart), nameof(MixedNameEnding))]
    private bool _isMixed;

    public bool IsSeparate => !IsMixed;

    /// <summary>Under "Save as": what the choice does with the stems switched on.</summary>
    public string FilesNote => UiText.Get(IsMixed ? "Export.MixedNote" : "Export.SeparateNote");

    /// <summary>The mixed file's name; null for separate files, and with no stem chosen.</summary>
    public string? MixedName => MixedNameEnding is null ? null : MixFileName.For(Title, Sources, ChosenStems, Format);

    /// <summary>The end of <see cref="MixedName"/>, what was left out: always shown whole.</summary>
    public string? MixedNameEnding => IsMixed && Stems.Any(s => s.IsOn) ? MixFileName.Ending(Sources, ChosenStems, Format) : null;

    /// <summary>The rest of <see cref="MixedName"/>, the title: cut when there is no room.</summary>
    public string? MixedNameStart => MixedName?[..^MixedNameEnding!.Length];

    /// <summary>Picks separate files or one mixed file (the "Save as" buttons).</summary>
    [RelayCommand]
    public void ChooseFiles(string? name) => IsMixed = name == "mixed";

    /// <summary>"Mixed file saved" is about the file just written, so another choice takes it away.</summary>
    private void ForgetMixedFile()
    {
        if (IsMixed) DoneFolder = null;
    }

    partial void OnIsMixedChanged(bool value) => DoneFolder = null;

    partial void OnFormatChanged(ExportFormat value) => ForgetMixedFile();

    // ---------------------------------------------------------------- stems

    /// <summary>The song's stems, each with a switch (all on when the sheet opens).</summary>
    public ObservableCollection<ExportStemChoice> Stems { get; } = [];

    private IReadOnlyList<string> Sources => _track?.Sources ?? [];

    private IReadOnlyList<string> ChosenStems => Stems.Where(s => s.IsOn).Select(s => s.Name).ToList();

    // ---------------------------------------------------------------- folder

    /// <summary>The folder chosen; the stems go into a folder named after the song inside it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FolderDisplay))]
    private string _folder;

    /// <summary>Where the files go, short: the chosen folder's last two names and the song's folder, "Music › Stem Splitter › Song".</summary>
    public string FolderDisplay => ShortPath(StemExporter.FolderPath(Folder, Title.Length > 0 ? Title : "track"));

    /// <summary>The last three names of a path, joined with ›.</summary>
    public static string ShortPath(string path)
    {
        var parts = path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" › ", parts.Skip(Math.Max(0, parts.Length - 3)));
    }

    /// <summary>Shows the folder picker.</summary>
    [RelayCommand]
    public async Task ChooseFolder()
    {
        if (PickFolder is null) return;
        if (await PickFolder(Folder) is { Length: > 0 } picked) Folder = picked;
    }

    // ---------------------------------------------------------------- estimate

    /// <summary>One line: how many files, and about how much space: "4 files, about 129 MB".</summary>
    public string SizeText
    {
        get
        {
            var count = Stems.Count(s => s.IsOn);
            if (count == 0) return UiText.Get("Export.NoStems");
            if (IsMixed) count = 1;
            var bytes = ExportFormats.EstimateBytes(Format, _track?.Duration ?? 0, 2, _track?.SampleRate ?? 44100, count, _m4aBitsPerSecond);
            return UiText.Plural("Export.Size", count, Size(bytes));
        }
    }

    /// <summary>A size in the units people read: "129 MB", "1.4 GB", "820 KB".</summary>
    public static string Size(long bytes) => bytes switch
    {
        >= 1_000_000_000 => UiText.Format("Format.Gigabytes", (bytes / 1e9).ToString("0.0", CultureInfo.CurrentCulture)),
        >= 1_000_000 => UiText.Format("Format.Megabytes", Math.Round(bytes / 1e6).ToString(CultureInfo.CurrentCulture)),
        _ => UiText.Format("Format.Kilobytes", Math.Max(1, Math.Round(bytes / 1e3)).ToString(CultureInfo.CurrentCulture)),
    };

    // ---------------------------------------------------------------- export

    /// <summary>True while the files are being written.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportCommand))]
    private bool _isExporting;

    /// <summary>Fraction written, 0 to 1.</summary>
    [ObservableProperty]
    private double _progress;

    /// <summary>What is being written now.</summary>
    [ObservableProperty]
    private string _progressText = string.Empty;

    /// <summary>The folder the last export wrote, once it is done; null before.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDone), nameof(DoneText), nameof(CancelText))]
    private string? _doneFolder;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DoneText))]
    private int _doneCount;

    /// <summary>The export finished: the sheet offers to show the files.</summary>
    public bool IsDone => DoneFolder is not null;

    /// <summary>"4 stems saved in Practice Track.", or "Mixed file saved in Practice Track."</summary>
    public string DoneText => DoneFolder is null ? string.Empty
        : IsMixed ? UiText.Format("Export.MixedDone", Path.GetFileName(DoneFolder))
        : UiText.Plural("Export.Done", DoneCount, Path.GetFileName(DoneFolder));

    /// <summary>The footer's left button: Cancel, then Done once the files are written.</summary>
    public string CancelText => UiText.Get(IsDone ? "Export.DoneButton" : "Export.Cancel");

    /// <summary>"Show in Finder", "Show in File Explorer", "Show in the file manager".</summary>
    public string ShowInFolderText => UiText.Format("Export.ShowIn", UiText.Core(PlatformWording.FileManager(PlatformWording.Current)));

    private bool CanExport => !IsExporting && _track is not null && Stems.Any(s => s.IsOn);

    /// <summary>Opens the sheet for a fully separated song.</summary>
    public void Open(TrackInfo track)
    {
        _track = track;
        Title = track.Title;
        IsMixed = false;
        Stems.Clear();
        for (var i = 0; i < track.Sources.Count; i++)
        {
            var stem = new ExportStemChoice(track.Sources[i], i);
            stem.PropertyChanged += (_, _) => OnStemsChanged();
            Stems.Add(stem);
        }
        if (Format == ExportFormat.M4a && !_m4a.Supported) Format = ExportFormat.Wav;
        DoneFolder = null;
        Progress = 0;
        ProgressText = string.Empty;
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(FormatNote));
        ExportCommand.NotifyCanExecuteChanged();
        IsOpen = true;
    }

    private void OnStemsChanged()
    {
        ForgetMixedFile();
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(MixedName));
        OnPropertyChanged(nameof(MixedNameStart));
        OnPropertyChanged(nameof(MixedNameEnding));
        ExportCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Writes the chosen stems, or the one file they are mixed in.</summary>
    [RelayCommand(CanExecute = nameof(CanExport))]
    public async Task Export()
    {
        if (_track is null) return;
        IsExporting = true;
        DoneFolder = null;
        _running = new CancellationTokenSource();
        try
        {
            var progress = new Progress<CommandProgress>(p =>
            {
                Progress = p.Fraction ?? Progress;
                ProgressText = p.Message;
            });
            var args = new { id = _track.Id, outputDir = Folder, format = Format.Extension(), stem = ChosenStems, mix = IsMixed };
            var result = await _bus.RunAsync<ExportFilesResult>(UiCommandNames.Export, args, progress, _running.Token);
            if (!result.Ok) { _onError(result.Error!); return; }
            DoneCount = result.Value!.Files.Count;
            DoneFolder = result.Value.OutputDir;
        }
        catch (OperationCanceledException)
        {
            // closed while writing: the files already written stay, the one being written is never left half-written
        }
        finally
        {
            IsExporting = false;
            _running?.Dispose();
            _running = null;
        }
    }

    /// <summary>Shows the exported files in the file manager.</summary>
    [RelayCommand]
    public async Task ShowInFolder()
    {
        if (DoneFolder is null) return;
        if (await _bus.RunAsync(UiCommandNames.ShellReveal, new { path = DoneFolder }) is { } error) _onError(error);
    }

    /// <summary>Closes the sheet; an export still writing stops after the file it is on.</summary>
    [RelayCommand]
    public void Close()
    {
        _running?.Cancel();
        IsOpen = false;
    }
}

/// <summary>One stem in the Export sheet, with its switch.</summary>
public sealed partial class ExportStemChoice(string name, int index) : ObservableObject
{
    /// <summary>The stem's name as the library knows it (<c>drums</c>).</summary>
    public string Name { get; } = name;

    /// <summary>Its place in the song's stems, for its color.</summary>
    public int Index { get; } = index;

    /// <summary>The stem as the strips label it ("Drums").</summary>
    public string Label { get; } = Format.StemLabel(name);

    [ObservableProperty]
    private bool _isOn = true;
}
