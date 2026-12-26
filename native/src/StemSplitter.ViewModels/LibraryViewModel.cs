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
/// keeps it, exports its stems, shows its file, or deletes it. When the kept songs use more than the limit for the
/// others, a review lists only them, largest first.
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
    [NotifyPropertyChangedFor(nameof(Heading), nameof(HeadingTip), nameof(ShowsHeadingLink))]
    private bool _isEmpty = true;

    /// <summary>There is something for the empty screen's "Open again" row.</summary>
    [ObservableProperty]
    private bool _hasRecent;

    /// <summary>What is wrong with the library as a whole, at the top of the drawer; null when all is well.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Heading), nameof(HeadingTip), nameof(ReviewNotice))]
    private string? _notice;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Heading), nameof(HeadingTip), nameof(ShowsHeadingLink))]
    private LibrarySpaceInfo? _space;

    /// <summary>
    /// The line at the top of the drawer. In the review: what the kept songs use. Otherwise what is wrong, else that the
    /// kept songs use a lot, else what the songs use, else (an empty library) null, and the view shows the introduction.
    /// </summary>
    public string? Heading =>
        IsReviewing ? UiText.Format("Library.ReviewSpace", Format.Gigabytes(Space?.KeptBytes ?? 0))
        : Notice ?? (!ShowsSpace ? null : KeepsTooMuch ? UiText.Format("Library.KeptSpace", Format.Gigabytes(Space!.KeptBytes)) : SpaceLine);

    /// <summary>The line's tooltip: what happens at the limit, after the figures when the line doesn't give them itself.</summary>
    public string? HeadingTip
    {
        get
        {
            if (!ShowsSpace || IsReviewing || Notice is not null) return null;
            string limit = UiText.Format("Library.SpaceTip", Format.Gigabytes(Space!.MaxBytes));
            return KeepsTooMuch ? SpaceLine + " " + limit : limit;
        }
    }

    private string SpaceLine => UiText.Format("Library.Space", Format.Gigabytes(Space!.KeptBytes), Format.Gigabytes(Space.OtherBytes), Format.Gigabytes(Space.MaxBytes));

    private bool ShowsSpace => !IsEmpty && Space is not null;

    /// <summary>The kept songs alone use more than the limit for the others. They don't count towards it, so nothing else says so.</summary>
    private bool KeepsTooMuch => ShowsSpace && Space!.KeptBytes > Space.MaxBytes;

    // ---- the review of the kept songs ----

    /// <summary>
    /// The drawer shows the kept songs, largest first. It lasts until the person ends it or closes the drawer, whatever
    /// happens to the songs meanwhile.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Rows), nameof(Heading), nameof(HeadingTip), nameof(ReviewNotice), nameof(ShowsHeadingLink), nameof(HeadingLink), nameof(HeadingLinkTip))]
    private bool _isReviewing;

    /// <summary>
    /// The review's songs. A row keeps its place, also when its song is no longer kept, so a slip is easy to undo; it
    /// leaves only with its song.
    /// </summary>
    private readonly ObservableCollection<LibraryItemViewModel> _reviewed = [];

    /// <summary>The songs the drawer lists.</summary>
    public ObservableCollection<LibraryItemViewModel> Rows => IsReviewing ? _reviewed : Items;

    /// <summary>What is wrong with the library, above the review's own line.</summary>
    public string? ReviewNotice => IsReviewing ? Notice : null;

    /// <summary>How to free space: in the review, while it has songs.</summary>
    [ObservableProperty]
    private bool _showsReviewHint;

    /// <summary>There is a link after the line: into the review, or out of it. What is wrong with the library doesn't hide it, since too little room is one of those things.</summary>
    public bool ShowsHeadingLink => IsReviewing || KeepsTooMuch;

    /// <summary>"Review songs" or "Show all songs".</summary>
    public string HeadingLink => UiText.Get(IsReviewing ? "Library.ShowAll" : "Library.Review");

    /// <summary>What the link does.</summary>
    public string HeadingLinkTip => UiText.Get(IsReviewing ? "Library.ShowAllTip" : "Library.ReviewTip");

    /// <summary>Begins the review, or goes back to all songs.</summary>
    [RelayCommand]
    private void ToggleReview() => Review(!IsReviewing);

    private void Review(bool on)
    {
        if (on == IsReviewing) return;
        foreach (var item in Items)
        {
            item.IsConfirmingDelete = false;
            item.IsReviewed = on;
        }
        _reviewed.Clear();
        if (on)
            foreach (var item in Items.Where(i => i.IsKept).OrderByDescending(i => i.Track.Bytes)) _reviewed.Add(item);
        IsReviewing = on;
        ShowsReviewHint = _reviewed.Count > 0;
    }

    partial void OnIsOpenChanged(bool value)
    {
        if (!value) Review(false);
    }

    /// <summary>Takes gone songs out of the review and puts newly kept ones in by their size. Nothing else moves.</summary>
    private void UpdateReview()
    {
        if (!IsReviewing) return;
        var there = Items.ToHashSet();
        for (int i = _reviewed.Count - 1; i >= 0; i--)
            if (!there.Contains(_reviewed[i])) _reviewed.RemoveAt(i);
        foreach (var item in Items)
        {
            item.IsReviewed = true;
            if (!item.IsKept || _reviewed.Contains(item)) continue;
            int at = 0;
            while (at < _reviewed.Count && _reviewed[at].Track.Bytes >= item.Track.Bytes) at++;
            _reviewed.Insert(at, item);
        }
        ShowsReviewHint = _reviewed.Count > 0;
    }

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

    // Counts what this window changes itself. A reading that began before a change says how things were, so it is read again.
    private int _changes;

    // Songs being deleted: gone from the list at once, although the command waits for a split to stop.
    private readonly HashSet<string> _deleting = new(StringComparer.Ordinal);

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
            while (true)
            {
                int before = _changes;
                var result = await _bus.RunAsync<LibraryListResult>(UiCommandNames.LibraryList);
                if (!result.Ok) { _onError(result.Error!); return; }
                if (before != _changes) continue;
                Notice = UiText.CoreOrNull(result.Value!.Notice);
                Show(result.Value.Tracks);
                Space = result.Value.Space;
                return;
            }
        }
        finally { _refreshing = false; }
    }

    /// <summary>
    /// Brings the rows up to date. A song keeps its row, so a scrolled list, an open menu, a delete question and the focus
    /// stay where they are while a split goes on.
    /// </summary>
    private void Show(IReadOnlyList<TrackInfo> tracks)
    {
        var now = _now();
        var shown = tracks.Where(t => !_deleting.Contains(t.Id)).ToList();
        for (int i = 0; i < shown.Count; i++)
        {
            int at = i;
            while (at < Items.Count && Items[at].Track.Id != shown[i].Id) at++;
            if (at == Items.Count) Items.Insert(i, new LibraryItemViewModel(shown[i], now, this));
            else
            {
                if (at != i) Items.Move(at, i);
                Items[i].Update(shown[i], now);
            }
        }
        while (Items.Count > shown.Count) Items.RemoveAt(Items.Count - 1);
        UpdateReview();
        MarkActive(ActiveId);
        ShowRecent();
    }

    private void ShowRecent()
    {
        var recent = Items.Where(i => i.Track.Id != ActiveId).Take(4).ToList();
        if (!recent.SequenceEqual(Recent))
        {
            Recent.Clear();
            foreach (var item in recent) Recent.Add(item);
        }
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
        string id = item.Track.Id;
        item.IsConfirmingDelete = false;
        int at = Items.IndexOf(item);
        if (at < 0 || !_deleting.Add(id)) return;
        _changes++;
        int reviewedAt = _reviewed.IndexOf(item);
        Items.RemoveAt(at);
        UpdateReview();
        ShowRecent();
        var error = await _bus.RunAsync(UiCommandNames.LibraryDelete, new { id });
        _deleting.Remove(id);
        _changes++;
        if (error is not null)
        {
            _onError(error);
            if (Items.All(i => i.Track.Id != id))
            {
                Items.Insert(Math.Min(at, Items.Count), item);
                if (IsReviewing && reviewedAt >= 0) _reviewed.Insert(Math.Min(reviewedAt, _reviewed.Count), item); // its old place, kept or not
                item.IsReviewed = IsReviewing;
                UpdateReview();
            }
            ShowRecent();
        }
        await Refresh();
    }

    internal async Task Keep(LibraryItemViewModel item, bool keep)
    {
        _changes++;
        item.IsKept = keep;
        var error = await _bus.RunAsync(UiCommandNames.LibraryKeep, new { id = item.Track.Id, on = keep });
        _changes++;
        if (error is not null)
        {
            item.IsKept = !keep;
            _onError(error);
        }
        await Refresh();
    }

    /// <summary>The limit for the songs that are not kept, as "20".</summary>
    internal string LimitText => Format.Gigabytes(Space?.MaxBytes ?? 0);

    internal Task Export(LibraryItemViewModel item) => ExportTrack is null ? Task.CompletedTask : ExportTrack(item.Track);

    internal async Task Reveal(LibraryItemViewModel item)
    {
        if (await _bus.RunAsync(UiCommandNames.ShellReveal, new { track = item.Track.Id }) is { } error) _onError(error);
    }

    internal void AskDelete(LibraryItemViewModel item)
    {
        foreach (var other in Items) other.IsConfirmingDelete = ReferenceEquals(other, item);
    }

    /// <summary>Takes back an open delete question (Esc). False when there is none.</summary>
    public bool CancelDelete()
    {
        if (Items.FirstOrDefault(i => i.IsConfirmingDelete) is not { } asking) return false;
        asking.IsConfirmingDelete = false;
        return true;
    }
}

/// <summary>One row in the library drawer.</summary>
public sealed partial class LibraryItemViewModel : ObservableObject
{
    private readonly LibraryViewModel _owner;

    public LibraryItemViewModel(TrackInfo track, DateTimeOffset now, LibraryViewModel owner)
    {
        _owner = owner;
        _track = track;
        Update(track, now);
    }

    internal void Update(TrackInfo track, DateTimeOffset now)
    {
        Age = track.LastUsed is { } used ? Format.Ago(used, now) : string.Empty;
        IsKept = track.Kept;
        Track = track;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(Length), nameof(IsComplete), nameof(Progress), nameof(DeletePrompt), nameof(ExportTip), nameof(Size), nameof(ReviewMark), nameof(ReviewMarkTip), nameof(ReviewHelp))]
    [NotifyCanExecuteChangedFor(nameof(ExportCommand))]
    private TrackInfo _track;

    /// <summary>The title from the file's tags, or the file name.</summary>
    public string Title => Track.Title;

    /// <summary>Length, as "3:05".</summary>
    public string Length => Format.Time(Track.Duration);

    /// <summary>When it was last opened, as "14 minutes ago".</summary>
    [ObservableProperty]
    private string _age = string.Empty;

    /// <summary>A kept live session rather than a file.</summary>
    public bool IsCapture => Track.IsCapture;

    /// <summary>The menu has a Keep item. Live sessions are always kept, so theirs has none.</summary>
    public bool CanKeep => !IsCapture;

    /// <summary>Never removed to make room: the tick in the menu.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsKept), nameof(ReviewMark), nameof(ReviewMarkTip), nameof(ReviewHelp))]
    private bool _isKept;

    /// <summary>The row says "Kept".</summary>
    public bool ShowsKept => IsKept && CanKeep;

    /// <summary>The drawer shows the review of the kept songs, where a row says more.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReviewMark), nameof(ReviewMarkTip), nameof(ReviewHelp))]
    private bool _isReviewed;

    /// <summary>What it uses on disk, as "2.8 GB".</summary>
    public string Size => Format.DiskSize(Track.Bytes);

    // Stopping to keep a song with the person's own work frees nothing: the clean-up never takes it.
    private bool HasOwnWorkOnly => !IsKept && Track.OwnWork;

    /// <summary>In the review: a live session is the only copy; a song no longer kept says what can happen to it. Null for a kept song.</summary>
    public string? ReviewMark => !IsReviewed ? null
        : IsCapture ? UiText.Get("Library.OnlyCopy")
        : IsKept ? null
        : UiText.Get(HasOwnWorkOnly ? "Library.OwnWork" : "Library.MayGo");

    /// <summary>The words' tooltip.</summary>
    public string? ReviewMarkTip => !IsReviewed || IsCapture || IsKept ? null
        : HasOwnWorkOnly ? UiText.Get("Library.OwnWorkTip") : UiText.Format("Library.MayGoTip", _owner.LimitText);

    /// <summary>In the review, what a screen reader says after the row's name.</summary>
    public string? ReviewHelp => !IsReviewed ? null
        : IsCapture ? UiText.Format("Library.ReviewLiveHelp", Size)
        : IsKept ? UiText.Format("Library.ReviewKeptHelp", Size)
        : UiText.Format("Library.ReviewStoppedHelp", Size, ReviewMark!, ReviewMarkTip!);

    /// <summary>Every chunk separated.</summary>
    public bool IsComplete => Track.Complete;

    /// <summary>Fraction separated, for an unfinished track's small bar.</summary>
    public double Progress => Track.Complete || Track.NumChunks == 0 ? 1 : (double)Track.ChunksReady.Count(r => r) / Track.NumChunks;

    /// <summary>
    /// What the delete question says. A song that is also in Play Music Online says so, and names the person's own work when
    /// there is any; everybody else reads the short text.
    /// </summary>
    public string DeletePrompt => UiText.Format((IsCapture, Track.Shared, Track.OwnWork) switch
    {
        (false, false, _) => "Library.DeleteTrack",
        (false, true, false) => "Library.DeleteShared",
        (false, true, true) => "Library.DeleteSharedWork",
        (true, false, _) => "Library.DeleteCapture",
        (true, true, false) => "Library.DeleteCaptureShared",
        (true, true, true) => "Library.DeleteCaptureSharedWork",
    }, Title);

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

    /// <summary>Keeps the song, or stops keeping it.</summary>
    [RelayCommand]
    private Task Keep() => _owner.Keep(this, !IsKept);

    /// <summary>Asks for confirmation in the row.</summary>
    [RelayCommand]
    private void AskDelete() => _owner.AskDelete(this);

    /// <summary>Deletes after the confirmation.</summary>
    [RelayCommand]
    private Task ConfirmDelete() => _owner.Delete(this);

    /// <summary>Deletes nothing.</summary>
    [RelayCommand]
    private void CancelDelete() => IsConfirmingDelete = false;
}
