using StemSplitter.Core.Platform;
using StemSplitter.Core.Localization;

namespace StemSplitter.Platform.Mac.Updates;

/// <summary>
/// Updates on macOS through Sparkle 2 (<c>libstemupdater</c>, <c>native/shim/stemupdater-mac</c>). Registered for the app
/// only; the app starts it through <see cref="IStartsWithUi"/> once Avalonia has started <c>NSApplication</c>.
/// </summary>
/// <remarks>
/// <para><b>Availability</b>, in order: the bundle's <c>SUFeedURL</c> (dev builds have none: "This build has no update
/// feed."), https unless it is a loopback test feed, <c>SUPublicEDKey</c>, then the shim and Sparkle loading with the
/// expected ABI. A Sparkle that refuses to start makes it unavailable with Sparkle's sentence.</para>
/// <para><b>Settings</b> live in Sparkle (the app's user defaults): <c>SUEnableAutomaticChecks</c> and
/// <c>SUScheduledCheckInterval</c> in Info.plist set the defaults (on, one day); Sparkle's own alert offers automatic
/// download. With automatic download on, an update installs when the app quits, so a session is never interrupted: the
/// app never passes the install-immediately flag.</para>
/// <para><b>Threads:</b> every call may come from any thread (the shim hops to the main queue); events, and so
/// <see cref="StatusChanged"/>, arrive on the main thread, which is Avalonia's UI thread on macOS.</para>
/// </remarks>
public sealed class MacSparkleUpdates : IUpdateService, IStartsWithUi
{
    /// <summary>A dev build (no <c>STEM_RELEASE=1</c>) carries no feed.</summary>
    public static string NoFeedReason => CoreText.Get("Updates.NoFeed");

    /// <summary>A feed that is not https (loopback test feeds excepted).</summary>
    public static string InsecureFeedReason => CoreText.Get("Updates.InsecureFeed");

    /// <summary>A feed without the key that checks each update's signature.</summary>
    public static string NoKeyReason => CoreText.Get("Updates.NoKey");

    private const string StartFailurePrefix = "Sparkle could not start";

    private readonly IReadOnlyDictionary<string, string> _info;
    private readonly ISparkleShim _shim;
    private readonly StemUpdaterNative.StartFlags _flags;
    private readonly object _gate = new();
    private Capability? _availability;
    private string? _startFailure;
    private bool _started;
    private TaskCompletionSource<UpdateInfo?>? _probe;
    private bool _noUpdateThisCycle; // main thread only: Sparkle reports "no update" again as an abort (SUNoUpdateError)

    /// <summary>The running bundle's Info.plist and the real shim.</summary>
    public MacSparkleUpdates() : this(MacBundleInfo.FromCurrentProcess(), new SparkleShim()) { }

    /// <summary>Tests: a given Info.plist and shim. <paramref name="flags"/> is for automated update tests only.</summary>
    internal MacSparkleUpdates(IReadOnlyDictionary<string, string> info, ISparkleShim shim,
        StemUpdaterNative.StartFlags flags = StemUpdaterNative.StartFlags.None)
    {
        _info = info;
        _shim = shim;
        _flags = flags;
    }

    /// <inheritdoc />
    public Capability Availability
    {
        get
        {
            lock (_gate)
            {
                if (_startFailure is not null) return Capability.No(_startFailure);
                return _availability ??= Assess();
            }
        }
    }

    private Capability Assess()
    {
        if (!OperatingSystem.IsMacOS()) return Capability.No(StemUpdaterNative.NotMacReason);
        if (!_info.TryGetValue("SUFeedURL", out var feed) || string.IsNullOrWhiteSpace(feed)) return Capability.No(NoFeedReason);
        if (!Uri.TryCreate(feed.Trim(), UriKind.Absolute, out var uri)
            || !(uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)))
            return Capability.No(InsecureFeedReason);
        if (!_info.TryGetValue("SUPublicEDKey", out var key) || string.IsNullOrWhiteSpace(key)) return Capability.No(NoKeyReason);
        return _shim.Probe();
    }

    private bool Running
    {
        get { lock (_gate) return _started && _startFailure is null; }
    }

    /// <summary>Starts Sparkle (its scheduled checks begin). Does nothing when updates are unavailable or it has started.</summary>
    public void StartWithUi()
    {
        if (!Availability.Supported) return;
        lock (_gate)
        {
            if (_started) return;
            _started = true;
        }
        // On the main thread the shim starts Sparkle before returning, so a start failure arrives as an event inside this call.
        if (_shim.Start(_flags, OnEvent, out var error) != 0)
            Fail(string.IsNullOrWhiteSpace(error) ? StartFailurePrefix + "." : error);
    }

    /// <inheritdoc />
    public Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        if (!Running) return Task.FromResult<UpdateInfo?>(null);
        TaskCompletionSource<UpdateInfo?> probe;
        lock (_gate)
        {
            if (_probe is { } running) return running.Task.WaitAsync(ct);
            probe = _probe = new TaskCompletionSource<UpdateInfo?>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        if (_shim.ProbeForUpdate() != 0) Settle(p => p.TrySetResult(null));
        return probe.Task.WaitAsync(ct);
    }

    /// <inheritdoc />
    public bool CanCheckInteractively => Running && _shim.CanCheck;

    /// <inheritdoc />
    public void CheckInteractively()
    {
        if (!Running) throw new InvalidOperationException(Availability.Reason ?? CoreText.Get("Updates.NotStarted"));
        _shim.CheckForUpdates();
    }

    /// <inheritdoc />
    public bool AutomaticChecks
    {
        get => Availability.Supported && _shim.AutomaticChecks;
        set
        {
            if (Availability.Supported) _shim.AutomaticChecks = value;
        }
    }

    /// <inheritdoc />
    public bool AutomaticDownloads => Availability.Supported && _shim.AutomaticDownloads;

    /// <inheritdoc />
    public event EventHandler<UpdateStatus>? StatusChanged;

    private void OnEvent(StemUpdaterNative.EventKind kind, string? text)
    {
        switch (kind)
        {
            case StemUpdaterNative.EventKind.FoundUpdate:
                Settle(p => p.TrySetResult(new UpdateInfo(text ?? string.Empty)));
                Raise(new UpdateStatus(UpdateStatusKind.Found, Version: text));
                break;
            case StemUpdaterNative.EventKind.NoUpdate:
                _noUpdateThisCycle = true;
                Settle(p => p.TrySetResult(null));
                Raise(new UpdateStatus(UpdateStatusKind.UpToDate, Message: text));
                break;
            case StemUpdaterNative.EventKind.Aborted when text is not null && text.StartsWith(StartFailurePrefix, StringComparison.Ordinal):
                Fail(text);
                break;
            case StemUpdaterNative.EventKind.Aborted when _noUpdateThisCycle:
                break; // the same "no update" again, not a failure
            case StemUpdaterNative.EventKind.Aborted:
                Settle(p => p.TrySetException(new InvalidOperationException(text ?? CoreText.Get("Updates.CheckFailed"))));
                Raise(new UpdateStatus(UpdateStatusKind.Failed, Message: text));
                break;
            case StemUpdaterNative.EventKind.WillInstall:
                Raise(new UpdateStatus(UpdateStatusKind.WillInstall, Version: text));
                break;
            case StemUpdaterNative.EventKind.WillRelaunch:
                Raise(new UpdateStatus(UpdateStatusKind.WillRelaunch));
                break;
            case StemUpdaterNative.EventKind.Downloaded:
                Raise(new UpdateStatus(UpdateStatusKind.Downloaded, Version: text));
                break;
            case StemUpdaterNative.EventKind.FinishedCycle:
                bool noUpdate = _noUpdateThisCycle;
                _noUpdateThisCycle = false;
                if (text is null || noUpdate) Settle(p => p.TrySetResult(null));
                else Settle(p => p.TrySetException(new InvalidOperationException(text)));
                Raise(new UpdateStatus(UpdateStatusKind.Finished, Message: noUpdate ? null : text));
                break;
        }
    }

    /// <summary>Sparkle could not start: unavailable from now on, with its sentence.</summary>
    private void Fail(string message)
    {
        lock (_gate) _startFailure = message;
        Settle(p => p.TrySetResult(null));
        Raise(new UpdateStatus(UpdateStatusKind.Failed, Message: message));
    }

    /// <summary>Completes the pending quiet check, if there is one.</summary>
    private void Settle(Action<TaskCompletionSource<UpdateInfo?>> complete)
    {
        TaskCompletionSource<UpdateInfo?>? probe;
        lock (_gate)
        {
            probe = _probe;
            _probe = null;
        }
        if (probe is not null) complete(probe);
    }

    private void Raise(UpdateStatus status) => StatusChanged?.Invoke(this, status);
}
