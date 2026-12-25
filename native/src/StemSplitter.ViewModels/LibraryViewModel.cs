using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StemSplitter.ViewModels.Commands;
using StemSplitter.ViewModels.Display;
using StemSplitter.ViewModels.Localization;
using StemSplitter.ViewModels.State;

namespace StemSplitter.ViewModels;

/// <summary>
/// The library drawer: recent tracks, click to open, delete with an in-window confirmation; a song's right-click menu
/// exports its stems, shows its file, or deletes it.
/// </summary>
public sealed partial class LibraryViewModel : ObservableObject
{
    private readonly BusClient _bus;
    private readonly Action<string> _onError;
    private readonly Func<TrackInfo, Task> _open;
    private readonly Func<DateTimeOffset> _now;

    public LibraryViewModel(BusClient bus, Action<string> onError, Func<TrackInfo, Task> open, Func<DateTimeOffset> now)
    {
        _bus = bus;
        _onError = onError;
        _open = open;
        _now = now;
    }

    /// <summary>Set by the window: opens the Export sheet for a song (its right-click menu).</summary>
    public Func<TrackInfo, Task>? ExportTrack { get; set; }

    /// <summary>Every track, most recently used first.</summary>
    public ObservableCollection<LibraryItemViewModel> Items { get; } = [];

    /// <summary>The first few, for the empty screen's "Open again" row.</summary>
    public ObservableCollection<LibraryItemViewModel> Recent { get; } = [];

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private bool _isEmpty = true;

    /// <summary>There is something for the empty screen's "Open again" row.</summary>
    [ObservableProperty]
    private bool _hasRecent;

    /// <summary>What is wrong with the library as a whole, in the place of the drawer's introduction; null when all is well.</summary>
    [ObservableProperty]
    private string? _notice;

    /// <summary>The id of the track that is open now, so the drawer can mark it.</summary>
    public string? ActiveId { get; private set; }

    /// <summary>Opens the drawer and refreshes the list.</summary>
    [RelayCommand]
    public async Task Open()
    {
        IsOpen = true;
        await Refresh();
    }

    /// <summary>Closes the drawer.</summary>
    [RelayCommand]
    public void Close()
    {
        IsOpen = false;
        foreach (var item in Items) item.IsConfirmingDelete = false;
    }

    /// <summary>Opens or closes the drawer (the <c>L</c> key).</summary>
    public Task Toggle()
    {
        if (!IsOpen) return Open();
        Close();
        return Task.CompletedTask;
    }

    /// <summary>How often the open drawer reads the library again, so a track the other version made (or one still separating) shows up.</summary>
    public const double RefreshSeconds = 2;

    private double _sinceRefresh;
    private bool _refreshing;
    private string _signature = string.Empty;

    /// <summary>Called once per frame: while the drawer is open, reads the library again every <see cref="RefreshSeconds"/>.</summary>
    public void OnFrame(double dt)
    {
        if (!IsOpen) { _sinceRefresh = 0; return; }
        _sinceRefresh += dt;
        if (_sinceRefresh < RefreshSeconds || _refreshing) return;
        _sinceRefresh = 0;
        _ = Refresh();
    }

    /// <summary>Reads the library again.</summary>
    [RelayCommand]
    public async Task Refresh()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            var result = await _bus.RunAsync<LibraryListResult>(UiCommandNames.LibraryList);
            if (!result.Ok) { _onError(result.Error!); return; }
            Notice = UiText.CoreOrNull(result.Value!.Notice);
            Show(result.Value.Tracks);
        }
        finally { _refreshing = false; }
    }

    private void Show(IReadOnlyList<TrackInfo> tracks)
    {
        var now = _now();
        // Nothing changed since the last reading: leave the rows alone, so a scrolled list and an open delete prompt stay put.
        var signature = ActiveId + "#" + string.Join('|', tracks.Select(t => $"{t.Id}:{t.ChunksReady.Count(r => r)}/{t.NumChunks}:{t.LastUsed?.ToUnixTimeSeconds()}:{t.Title}"));
        if (signature == _signature && Items.Count == tracks.Count) return;
        _signature = signature;
        var confirming = Items.FirstOrDefault(i => i.IsConfirmingDelete)?.Track.Id;
        Items.Clear();
        foreach (var t in tracks) Items.Add(new LibraryItemViewModel(t, now, this) { IsConfirmingDelete = t.Id == confirming });
        Recent.Clear();
        foreach (var item in Items.Where(i => i.Track.Id != ActiveId).Take(4)) Recent.Add(item);
        MarkActive(ActiveId);
        IsEmpty = Items.Count == 0;
        HasRecent = Recent.Count > 0;
    }

    /// <summary>Marks the open track.</summary>
    public void MarkActive(string? id)
    {
        ActiveId = id;
        foreach (var item in Items) item.IsActive = item.Track.Id == id;
    }

    internal async Task Load(LibraryItemViewModel item)
    {
        IsOpen = false;
        await _open(item.Track);
    }

    internal async Task Delete(LibraryItemViewModel item)
    {
        var error = await _bus.RunAsync(UiCommandNames.LibraryDelete, new { id = item.Track.Id });
        if (error is not null)
        {
            item.IsConfirmingDelete = false;
            _onError(error);
            return;
        }
        Items.Remove(item);
        Recent.Remove(item);
        IsEmpty = Items.Count == 0;
        HasRecent = Recent.Count > 0;
    }

    internal Task Export(LibraryItemViewModel item) => ExportTrack is null ? Task.CompletedTask : ExportTrack(item.Track);

    internal async Task Reveal(LibraryItemViewModel item)
    {
        if (await _bus.RunAsync(UiCommandNames.ShellReveal, new { track = item.Track.Id }) is { } error) _onError(error);
    }

    internal void AskDelete(LibraryItemViewModel item)
    {
        foreach (var other in Items) other.IsConfirmingDelete = ReferenceEquals(other, item);
    }
}

/// <summary>One row in the library drawer.</summary>
public sealed partial class LibraryItemViewModel : ObservableObject
{
    private readonly LibraryViewModel _owner;

    public LibraryItemViewModel(TrackInfo track, DateTimeOffset now, LibraryViewModel owner)
    {
        Track = track;
        _owner = owner;
        var ready = track.ChunksReady.Count(r => r);
        Progress = track.Complete || track.NumChunks == 0 ? 1 : (double)ready / track.NumChunks;
        Age = track.LastUsed is { } used ? Format.Ago(used, now) : string.Empty;
    }

    public TrackInfo Track { get; }

    /// <summary>The title from the file's tags, or the file name.</summary>
    public string Title => Track.Title;

    /// <summary>Length, as "3:05".</summary>
    public string Length => Format.Time(Track.Duration);

    /// <summary>When it was last opened, as "14 minutes ago".</summary>
    public string Age { get; }

    /// <summary>A kept live session rather than a file.</summary>
    public bool IsCapture => Track.IsCapture;

    /// <summary>Every chunk separated.</summary>
    public bool IsComplete => Track.Complete;

    /// <summary>Fraction separated, for an unfinished track's small bar.</summary>
    public double Progress { get; }

    /// <summary>What the delete confirmation says.</summary>
    public string DeletePrompt => IsCapture
        ? UiText.Format("Library.DeleteCapture", Title)
        : UiText.Format("Library.DeleteTrack", Title);

    [ObservableProperty]
    private bool _isActive;

    [ObservableProperty]
    private bool _isConfirmingDelete;

    /// <summary>Opens this track.</summary>
    [RelayCommand]
    private Task Load() => _owner.Load(this);

    /// <summary>Opens the Export sheet for this song (only once it is fully separated).</summary>
    [RelayCommand(CanExecute = nameof(IsComplete))]
    private Task Export() => _owner.Export(this);

    /// <summary>Shows this song's file in the file manager.</summary>
    [RelayCommand]
    private Task Reveal() => _owner.Reveal(this);

    /// <summary>The menu item: "Show in Finder", "Show in File Explorer", "Show in the file manager".</summary>
    public string RevealText => UiText.Format("Library.ShowIn", UiText.Core(StemSplitter.Core.Platform.PlatformWording.FileManager(StemSplitter.Core.Platform.PlatformWording.Current)));

    /// <summary>The Export item's tooltip when the song is still separating.</summary>
    public string? ExportTip => IsComplete ? null : UiText.Get("Main.ExportNotSeparated");

    /// <summary>Asks for confirmation in the row.</summary>
    [RelayCommand]
    private void AskDelete() => _owner.AskDelete(this);

    /// <summary>Deletes after the confirmation.</summary>
    [RelayCommand]
    private Task ConfirmDelete() => _owner.Delete(this);

    /// <summary>Keeps the track.</summary>
    [RelayCommand]
    private void CancelDelete() => IsConfirmingDelete = false;
}
