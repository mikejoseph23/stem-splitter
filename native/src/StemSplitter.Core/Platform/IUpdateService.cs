using StemSplitter.Core.Localization;
namespace StemSplitter.Core.Platform;

/// <summary>An available update.</summary>
/// <param name="Version">The new version, as the user sees it.</param>
/// <param name="DownloadUrl">Where to get it, when the platform's updater says (Sparkle does not; it downloads itself).</param>
/// <param name="Notes">Release notes in plain text, when the platform's updater says.</param>
public sealed record UpdateInfo(string Version, Uri? DownloadUrl = null, string? Notes = null);

/// <summary>What an <see cref="UpdateStatus"/> reports.</summary>
public enum UpdateStatusKind
{
    /// <summary>A newer version is available (<see cref="UpdateStatus.Version"/>).</summary>
    Found,

    /// <summary>The app is up to date (<see cref="UpdateStatus.Message"/> may say why nothing was offered).</summary>
    UpToDate,

    /// <summary>An update has downloaded in the background and installs when the app quits.</summary>
    Downloaded,

    /// <summary>The update is about to be installed.</summary>
    WillInstall,

    /// <summary>The app is about to quit and relaunch into the new version.</summary>
    WillRelaunch,

    /// <summary>A check, download or install failed, or the updater could not start (<see cref="UpdateStatus.Message"/>).</summary>
    Failed,

    /// <summary>A check cycle ended (after the events above).</summary>
    Finished,
}

/// <summary>Something the platform's updater did. Raised by <see cref="IUpdateService.StatusChanged"/>.</summary>
/// <param name="Kind">What happened.</param>
/// <param name="Version">The update's version, for <see cref="UpdateStatusKind.Found"/>, <see cref="UpdateStatusKind.Downloaded"/> and <see cref="UpdateStatusKind.WillInstall"/>.</param>
/// <param name="Message">A readable reason, for <see cref="UpdateStatusKind.UpToDate"/> and <see cref="UpdateStatusKind.Failed"/>.</param>
public sealed record UpdateStatus(UpdateStatusKind Kind, string? Version = null, string? Message = null);

/// <summary>
/// Auto-update seam (<c>distribution-plan.md</c>, Contracts, Update Seam). The platform's updater owns the flow: on macOS
/// Sparkle shows its own windows, downloads, checks the EdDSA signature and installs. The app asks it to check, reads and
/// writes the one setting the app shows, and listens to what it does. Only the app registers a real one; the CLI, MCP and
/// tests get <see cref="NoUpdates"/>.
/// </summary>
public interface IUpdateService
{
    /// <summary>Whether this build can update itself, and if not, why in one sentence (dev builds: "This build has no update feed.").</summary>
    Capability Availability { get; }

    /// <summary>
    /// A quiet check with no UI: the available update, or null when up to date or when updates are unavailable. Usable by a
    /// command. Throws <see cref="InvalidOperationException"/> with the updater's sentence when the check itself fails.
    /// </summary>
    Task<UpdateInfo?> CheckAsync(CancellationToken ct = default);

    /// <summary>Whether a user-initiated check can start now (false while unavailable, before the start, and while one runs).</summary>
    bool CanCheckInteractively { get; }

    /// <summary>"Check for Updates…": the platform's own UI takes the flow from here. Throws when updates are unavailable.</summary>
    void CheckInteractively();

    /// <summary>
    /// Check for updates on a schedule (once a day). Kept by the platform's updater, so it survives a restart. Reads false
    /// and ignores writes while updates are unavailable.
    /// </summary>
    bool AutomaticChecks { get; set; }

    /// <summary>
    /// Download updates silently and install them on quit. The user sets it in the platform's own update alert; the app only
    /// reads it, to say that it takes effect only while <see cref="AutomaticChecks"/> is on.
    /// </summary>
    bool AutomaticDownloads { get; }

    /// <summary>What the updater did. Raised on the platform's UI thread (macOS) or any thread; handlers marshal for the UI.</summary>
    event EventHandler<UpdateStatus>? StatusChanged;
}

/// <summary>
/// No updates here: reports why, so a menu item and the settings can say it. The CLI, MCP and the headless host get the
/// default reason (they have no UI loop for an updater to run in); the per-OS stubs pass their own.
/// </summary>
public class NoUpdates : IUpdateService
{
    /// <summary>The reason for every head but the app.</summary>
    public static string AppOnlyReason => CoreText.Get("Updates.AppOnly");

    /// <summary>Updates come through the app.</summary>
    public NoUpdates() : this(AppOnlyReason) { }

    /// <summary>No updates, for the given user-readable reason.</summary>
    public NoUpdates(string reason) => Availability = Capability.No(reason);

    /// <inheritdoc />
    public Capability Availability { get; }

    /// <inheritdoc />
    public Task<UpdateInfo?> CheckAsync(CancellationToken ct = default) => Task.FromResult<UpdateInfo?>(null);

    /// <inheritdoc />
    public bool CanCheckInteractively => false;

    /// <inheritdoc />
    public void CheckInteractively() => throw new NotSupportedException(Availability.Reason);

    /// <inheritdoc />
    public bool AutomaticChecks
    {
        get => false;
        set { /* nothing to schedule: Availability says why */ }
    }

    /// <inheritdoc />
    public bool AutomaticDownloads => false;

    /// <inheritdoc />
    public event EventHandler<UpdateStatus>? StatusChanged
    {
        add { }
        remove { }
    }
}

/// <summary>
/// A service that can start only once the app's UI loop runs (Sparkle needs <c>NSApplication</c>). The app head calls
/// <see cref="StartWithUi"/> once, on the UI thread, right after its UI framework is up, through
/// <c>AppHost.StartWithUi()</c>; nothing else does. Only the app's host registers any.
/// </summary>
public interface IStartsWithUi
{
    /// <summary>Starts the service. Called once, on the UI thread. Never throws: a failure is reported through the service itself.</summary>
    void StartWithUi();
}
