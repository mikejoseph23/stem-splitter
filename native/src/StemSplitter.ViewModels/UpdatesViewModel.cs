using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StemSplitter.Core.Platform;
using StemSplitter.ViewModels.Localization;

namespace StemSplitter.ViewModels;

/// <summary>
/// "Check for Updates…" in the application menu and the Updates group in Settings, over <see cref="IUpdateService"/>.
/// The platform's updater owns the flow and its windows (Sparkle on macOS); this maps its state to what the menu and the
/// sheet show: whether checking is possible and why not, the one automatic-checks switch, and the last thing it did.
/// </summary>
public sealed partial class UpdatesViewModel : ObservableObject, IDisposable
{
    /// <summary>The application menu item's title (the macOS wording, with an ellipsis: it opens a window).</summary>
    public static string MenuTitle => UiText.Get("Updates.MenuTitle");

    /// <summary>Shown under the switch when the user chose silent downloads in the updater's alert but turned checks off.</summary>
    public static string DownloadsWaitText => UiText.Get("Updates.DownloadsWait");

    private readonly IUpdateService _updates;
    private readonly IUiDispatcher _dispatcher;
    private readonly Action<string> _onError;
    private bool _applying;

    public UpdatesViewModel(IUpdateService updates, IUiDispatcher dispatcher, Action<string> onError)
    {
        _updates = updates;
        _dispatcher = dispatcher;
        _onError = onError;
        _updates.StatusChanged += OnStatusChanged;
        Refresh();
    }

    /// <summary>This build can update itself.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MenuToolTip), nameof(DownloadsWaitForChecks), nameof(MenuEnabled))]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand))]
    private bool _isAvailable;

    /// <summary>Why this build cannot update itself (one sentence), or null when it can.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MenuToolTip))]
    private string? _unavailableReason;

    /// <summary>A user check can start now (the updater is idle).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MenuEnabled))]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand))]
    private bool _canCheckNow;

    /// <summary>The Settings switch: check once a day. Written through to the updater, which keeps it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DownloadsWaitForChecks))]
    private bool _automaticChecks;

    /// <summary>Silent downloads, as chosen in the updater's own alert (read only here).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DownloadsWaitForChecks))]
    private bool _automaticDownloads;

    /// <summary>The last thing the updater did, in a sentence for the Settings sheet, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string? _statusText;

    /// <summary>There is a <see cref="StatusText"/> to show.</summary>
    public bool HasStatus => StatusText is not null;

    /// <summary>The menu item is enabled: this build can update and no check is running.</summary>
    public bool MenuEnabled => CanCheck();

    /// <summary>The menu item's tooltip: the reason when it is disabled because this build cannot update.</summary>
    public string? MenuToolTip => IsAvailable ? null : UnavailableReason;

    /// <summary>Silent download is on but checks are off, so nothing would download: the sheet says so.</summary>
    public bool DownloadsWaitForChecks => IsAvailable && AutomaticDownloads && !AutomaticChecks;

    /// <summary>"Check for Updates…": hands the flow to the platform's updater, whose windows take it from here.</summary>
    [RelayCommand(CanExecute = nameof(CanCheck))]
    private void Check()
    {
        try
        {
            _updates.CheckInteractively();
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            _onError(UiText.Core(ex.Message));
        }
        Refresh();
    }

    private bool CanCheck() => IsAvailable && CanCheckNow;

    /// <summary>Reads the updater's state again (the sheet opening, the menu opening, after each event).</summary>
    public void Refresh()
    {
        var availability = _updates.Availability;
        _applying = true;
        try
        {
            IsAvailable = availability.Supported;
            UnavailableReason = availability.Supported ? null : UiText.CoreOrNull(availability.Reason);
            CanCheckNow = availability.Supported && _updates.CanCheckInteractively;
            AutomaticChecks = availability.Supported && _updates.AutomaticChecks;
            AutomaticDownloads = availability.Supported && _updates.AutomaticDownloads;
        }
        finally { _applying = false; }
    }

    partial void OnAutomaticChecksChanged(bool value)
    {
        if (_applying || !IsAvailable) return;
        _updates.AutomaticChecks = value;
    }

    private void OnStatusChanged(object? sender, UpdateStatus status) => _dispatcher.Post(() =>
    {
        if (Describe(status) is { } text) StatusText = text;
        Refresh();
    });

    /// <summary>The sentence for an event, or null for one that changes nothing on screen.</summary>
    public static string? Describe(UpdateStatus status) => status.Kind switch
    {
        UpdateStatusKind.Found => UiText.Format("Updates.Found", status.Version),
        UpdateStatusKind.UpToDate => UiText.Get("Updates.UpToDate"),
        UpdateStatusKind.Downloaded => UiText.Format("Updates.Downloaded", status.Version),
        UpdateStatusKind.WillInstall => UiText.Format("Updates.WillInstall", status.Version),
        UpdateStatusKind.Failed => string.IsNullOrWhiteSpace(status.Message) ? UiText.Get("Updates.Failed") : UiText.Format("Updates.FailedBecause", UiText.Core(status.Message)),
        _ => null,
    };

    public void Dispose() => _updates.StatusChanged -= OnStatusChanged;
}
