using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Platform;
using StemSplitter.ViewModels.Commands;
using StemSplitter.ViewModels.Display;
using StemSplitter.ViewModels.Localization;

namespace StemSplitter.ViewModels;

/// <summary>
/// "Share songs with Play Music Online" in Settings. Turn on checks first and then asks in place; only "Move and restart"
/// changes anything. Once on, it shows where the songs are and how the move goes. It can't be turned off.
/// </summary>
public sealed partial class SharingViewModel : ObservableObject
{
    private readonly BusClient _bus;
    private readonly Action<string> _onError;
    private readonly PlatformKind _os;
    private bool _reading, _again;

    public SharingViewModel(BusClient bus, Action<string> onError, PlatformKind? os = null)
    {
        _bus = bus;
        _onError = onError;
        _os = os ?? PlatformWording.Current;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShown), nameof(IsOffered), nameof(IsOn), nameof(IsInUse), nameof(IsFolderNamed), nameof(Folder), nameof(Body),
        nameof(Question), nameof(Notice), nameof(IsMoving), nameof(MoveText), nameof(MoveFraction), nameof(ShowsTurnOn))]
    private SharingInfo? _info;

    /// <summary>Why it can't be turned on now, found by the last try, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TurnOnText), nameof(TurnOnName), nameof(Notice))]
    private string? _problem;

    /// <summary>The question is open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsTurnOn))]
    private bool _isAsking;

    /// <summary>What a screen reader says about the move: its first count and its end, not every song.</summary>
    [ObservableProperty]
    private string _spokenMove = "";

    /// <summary>There is something to show: known by now, and there is a Play Music Online for this system.</summary>
    public bool IsShown => Info is { Status: not LibraryShareResult.Unsupported };

    /// <summary>Off, so it can be turned on.</summary>
    public bool IsOffered => Info?.Status == LibraryShareResult.Off;

    /// <summary>Turned on, whether the songs have moved or not.</summary>
    public bool IsOn => Info?.Status is LibraryShareResult.On or LibraryShareResult.TurnedOn;

    /// <summary>On, and this run uses the shared folder.</summary>
    public bool IsInUse => Info?.Status == LibraryShareResult.On;

    /// <summary>A variable decides the folder: only the folder shows.</summary>
    public bool IsFolderNamed => Info?.Status == LibraryShareResult.FolderNamed;

    /// <summary>The button is there: off, and its question isn't open.</summary>
    public bool ShowsTurnOn => IsOffered && !IsAsking;

    /// <summary>The folder as people write it.</summary>
    public string Folder => ShortPath(Info?.Folder ?? "", _os);

    /// <summary>Under the title: what turning on does, or where the songs are.</summary>
    public string Body => IsInUse ? UiText.Format("Sharing.On", Folder)
        : IsOffered ? UiText.Format(_os == PlatformKind.MacOS ? "Sharing.OffMac" : "Sharing.Off", Folder)
        : "";

    /// <summary>"Turn on", or "Try again" after a try that didn't work.</summary>
    public string TurnOnText => UiText.Get(Problem is null ? "Sharing.TurnOn" : "Sharing.TryAgain");

    /// <summary>"Share songs with Play Music Online"</summary>
    public string Title { get; } = UiText.Get("Sharing.Title");

    /// <summary>The button for a screen reader: the setting and what the button does.</summary>
    public string TurnOnName => UiText.Format("Sharing.NameWithState", Title, TurnOnText);

    /// <summary>"On"</summary>
    public string OnText { get; } = UiText.Get("Sharing.OnWord");

    /// <summary>The word On for a screen reader, with the setting's name.</summary>
    public string OnName => UiText.Format("Sharing.NameWithState", Title, OnText);

    /// <summary>"Move 34 songs (12.4 GB) and share them from now on? …"</summary>
    public string Question => Info is { Songs: > 0 } i ? UiText.Plural("Sharing.Ask", i.Songs, Format.Gigabytes(i.Bytes)) : UiText.Get("Sharing.AskNoSongs");

    /// <summary>The line with the warning sign, or null.</summary>
    public string? Notice => Info switch
    {
        { Status: LibraryShareResult.TurnedOn, Restarts: true } => UiText.Get("Sharing.Waiting"),
        { Status: LibraryShareResult.TurnedOn } => UiText.Get("Sharing.ByHand"),
        { Status: LibraryShareResult.On, Moving: false, Waiting: > 0 } i => UiText.Plural("Sharing.InUse", i.Waiting),
        { Status: LibraryShareResult.Off } => Problem,
        _ => null,
    };

    /// <summary>Songs are moving right now.</summary>
    public bool IsMoving => Info is { Status: LibraryShareResult.On, Moving: true };

    /// <summary>"Moving your songs: 12 of 34. …"</summary>
    public string MoveText => IsMoving ? UiText.Format("Sharing.Moving", Info!.MoveDone, Info.MoveTotal) : "";

    /// <summary>How far, from 0 to 1.</summary>
    public double MoveFraction => Info is { MoveTotal: > 0 } i ? (double)i.MoveDone / i.MoveTotal : 0;

    /// <summary>"Show in Finder"</summary>
    public string ShowFolderText => UiText.Get(_os switch
    {
        PlatformKind.MacOS => "Recorder.RevealMac",
        PlatformKind.Windows => "Recorder.RevealWindows",
        _ => "Recorder.RevealOther",
    });

    /// <summary>A path with <c>~</c> for the home folder, as people know it from a Mac. Unchanged on Windows.</summary>
    public static string ShortPath(string path, PlatformKind os)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return os != PlatformKind.Windows && home.Length > 1 && path.StartsWith(home + "/", StringComparison.Ordinal) ? "~/\u2060" + path[(home.Length + 1)..] : path; // the word joiner keeps "~/" and the first folder on one line
    }

    partial void OnInfoChanged(SharingInfo? oldValue, SharingInfo? newValue)
    {
        if (!IsOffered) (IsAsking, Problem) = (false, null);
        bool was = oldValue is { Status: LibraryShareResult.On, Moving: true };
        if (IsMoving && !was) SpokenMove = MoveText;
        else if (was && !IsMoving) SpokenMove = Notice is null ? Body : ""; // a notice speaks for itself
    }

    /// <summary>The sheet opens: an old problem is forgotten and things are read afresh.</summary>
    public Task Open()
    {
        (IsAsking, Problem) = (false, null);
        return Refresh();
    }

    /// <summary>Reads how things are. Calls that come while it reads are answered by one more reading.</summary>
    public async Task Refresh()
    {
        if (_reading) { _again = true; return; }
        _reading = true;
        try
        {
            do
            {
                _again = false;
                var result = await _bus.RunAsync<SharingInfo>(UiCommandNames.LibraryShare);
                if (result.Ok) Info = result.Value;
                else _onError(result.Error!);
            }
            while (_again);
        }
        finally { _reading = false; }
    }

    /// <summary>Turn on, or Try again: checks whether it can be done now, then asks.</summary>
    [RelayCommand]
    private async Task TurnOn()
    {
        var result = await _bus.RunAsync<SharingInfo>(UiCommandNames.LibraryShare, new { check = true });
        if (!result.Ok) { Problem = result.Error; return; }
        Problem = null;
        Info = result.Value;
        IsAsking = IsOffered;
    }

    /// <summary>Move and restart: the one click that decides it.</summary>
    [RelayCommand]
    private async Task Confirm()
    {
        if (!IsAsking) return;
        var result = await _bus.RunAsync<SharingInfo>(UiCommandNames.LibraryShare, new { accept = true });
        IsAsking = false;
        if (result.Ok) Info = result.Value;
        else Problem = result.Error;
    }

    /// <summary>Cancel, or Esc: nothing happened.</summary>
    [RelayCommand]
    private void Cancel() => IsAsking = false;

    /// <summary>Esc takes back only the question. False when there is none, so the key closes the sheet.</summary>
    public bool TakeBack()
    {
        if (!IsAsking) return false;
        IsAsking = false;
        return true;
    }

    /// <summary>Shows the folder in the file manager.</summary>
    [RelayCommand]
    private async Task ShowFolder()
    {
        if (Info is null) return;
        if (await _bus.RunAsync(UiCommandNames.ShellReveal, new { path = Info.Folder }) is { } error) _onError(error);
    }
}
