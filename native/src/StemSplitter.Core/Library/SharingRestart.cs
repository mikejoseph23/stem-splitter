using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Library;

/// <summary>What becomes of the restart that <see cref="LibrarySharing.TurnOn"/> needs.</summary>
public enum RestartPlan
{
    /// <summary>None is needed.</summary>
    None,

    /// <summary>The app restarts by itself as soon as it is quiet.</summary>
    WhenQuiet,

    /// <summary>It can't restart by itself: the songs move the next time somebody starts it.</summary>
    ByHand,
}

/// <summary>
/// Restarts the window app once after sharing was turned on, when nothing is playing, being split, recorded or exported.
/// The choice is on disk by then, so a restart that fails, or never comes, costs nothing but the wait: the next start does the
/// rest. It can't loop, because only <see cref="LibrarySharing.TurnOn"/> sets it off, and that does nothing once sharing is on.
/// </summary>
public sealed class SharingRestart : IDisposable
{
    /// <summary>How often it looks.</summary>
    public static readonly TimeSpan Look = TimeSpan.FromMilliseconds(500);

    /// <summary>How long it must have been quiet when something was going on before: a pause between two songs is not the end.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(10);

    private readonly LibrarySharing _sharing;
    private readonly IAppRelauncher _relauncher;
    private readonly Func<bool> _busy;
    private readonly TimeProvider _time;
    private readonly ILogger _log;
    private readonly object _gate = new();
    private Action<bool>? _quit;
    private ITimer? _timer;
    private bool _byAllowing;
    private long? _busyAt;
    private int _looks;
    private bool _disposed;

    /// <param name="sharing">What sets it off.</param>
    /// <param name="relauncher">Starts the app again.</param>
    /// <param name="busy">True while a restart would interrupt something.</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">The log.</param>
    public SharingRestart(LibrarySharing sharing, IAppRelauncher relauncher, Func<bool> busy, TimeProvider? time = null, ILogger<SharingRestart>? logger = null)
    {
        _sharing = sharing;
        _relauncher = relauncher;
        _busy = busy;
        _time = time ?? TimeProvider.System;
        _log = logger ?? NullLogger<SharingRestart>.Instance;
        _sharing.TurnedOn += OnTurnedOn;
    }

    /// <summary>What becomes of it.</summary>
    public RestartPlan Plan { get; private set; }

    /// <summary><see cref="Plan"/> changed. Raised on any thread.</summary>
    public event Action? Changed;

    /// <summary>
    /// The window app says that it can quit. <paramref name="quit"/> is called at most once, on any thread, when it is time; it
    /// starts the app again with <see cref="Relaunch"/> and quits. True asks for the new window to stay behind. Without this,
    /// as in a program without a window, the restart is up to the person.
    /// </summary>
    public void Attach(Action<bool> quit) => _quit = quit;

    /// <summary>Arranges for the new copy. False when that failed: then the app must not quit, and the person is told to do it.</summary>
    /// <param name="behind">The new window doesn't come to the front.</param>
    public bool Relaunch(bool behind)
    {
        try
        {
            _relauncher.RelaunchAfterExit(new Dictionary<string, string?>(), behind);
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _log.LogWarning(ex, "the app could not restart by itself; the songs move at the next start");
            Set(RestartPlan.ByHand);
            return false;
        }
    }

    private void OnTurnedOn(bool byAllowing)
    {
        lock (_gate)
        {
            if (_disposed || Plan != RestartPlan.None) return;
            _byAllowing = byAllowing;
            if (_quit is not null && _relauncher.Supported.Supported)
            {
                Plan = RestartPlan.WhenQuiet;
                _timer = _time.CreateTimer(_ => OnLook(), null, Look, Look);
            }
            else Plan = RestartPlan.ByHand;
        }
        _log.LogInformation("sharing was turned on; restart: {Plan}", Plan);
        Changed?.Invoke();
    }

    private void OnLook()
    {
        bool busy;
        try { busy = _busy(); }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "could not tell whether the app is busy");
            busy = true;
        }
        lock (_gate)
        {
            if (_timer is null || _disposed) return;
            _looks++;
            if (busy) _busyAt = _time.GetTimestamp();
            // The first look only counts: the command that turned sharing on, or the answer to the other app, is still going out.
            if (busy || _looks < 2 || _busyAt is { } at && _time.GetElapsedTime(at) < Settle) return;
            _timer.Dispose();
            _timer = null;
        }
        _log.LogInformation("nothing is going on: the app restarts to move the songs");
        _quit!(_byAllowing);
    }

    private void Set(RestartPlan plan)
    {
        lock (_gate) Plan = plan;
        Changed?.Invoke();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _sharing.TurnedOn -= OnTurnedOn;
            _timer?.Dispose();
            _timer = null;
        }
    }
}
