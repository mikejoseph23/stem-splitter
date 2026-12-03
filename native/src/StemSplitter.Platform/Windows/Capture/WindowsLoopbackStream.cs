using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Windows.Capture;

/// <summary>Timings for <see cref="WindowsLoopbackStream"/>. The defaults are the product's; tests shrink them.</summary>
internal sealed record WinStreamOptions
{
    /// <summary>How often the monitor thread looks at the capture.</summary>
    public TimeSpan PollEvery { get; init; } = TimeSpan.FromMilliseconds(100);

    /// <summary>How often the app's processes are listed again (to notice it quit, came back, or opened a new session).</summary>
    public TimeSpan AppCheckEvery { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>How long after the start with nothing from Windows before the capture says so.</summary>
    public TimeSpan NoCallbacksAfter { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How long an app may deliver only exact zeros, while Windows says it is playing sound, before the capture says so.</summary>
    public TimeSpan AppSilenceAfter { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>How long the whole system may deliver only exact zeros before the capture says so (a quiet system is normal).</summary>
    public TimeSpan SystemSilenceAfter { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Silence written after a volume change, so audio rendered before it never comes out at the new gain.</summary>
    public TimeSpan DuckSettle { get; init; } = TimeSpan.FromMilliseconds(150);

    /// <summary>False in tests, which call <see cref="WindowsLoopbackStream.Poll"/> themselves.</summary>
    public bool RunMonitor { get; init; } = true;

    /// <summary>The process id of this app (never an app target; the whole-system capture leaves its tree out).</summary>
    public int OwnPid { get; init; } = Environment.ProcessId;
}

/// <summary>
/// A capture of one app or of the whole system through WASAPI process loopback (<c>stemcapturewin</c>). It keeps the
/// capture pointed at the app, carries on through what Windows does, and tells the user in a sentence when something
/// changes:
/// <list type="bullet">
/// <item>the app quits: the capture says so and keeps running; when the app plays again (a new process tree) the capture
/// follows it;</item>
/// <item>the capture stops on its own (the output device went away): it is opened again;</item>
/// <item>nothing arrives, or only silence while Windows says the app is playing: a sentence, once, and another when audio
/// returns.</item>
/// </list>
/// With <see cref="CaptureOptions.MuteSource"/>, an app's sessions are turned down to -60 dB and the capture turned up by
/// the same amount (<see cref="SessionDucker"/>), so only the separated stems are heard; the level goes back when the stream
/// stops. The whole system is never turned down: that would be every app on the computer, and the compensation would be
/// wrong for any app that starts playing during the capture.
/// </summary>
/// <remarks>
/// A monitor thread polls every 100 ms; <see cref="Read"/> may be called from any other thread. Events are raised on the
/// monitor thread, never from <see cref="Read"/>.
/// </remarks>
internal sealed class WindowsLoopbackStream : ICaptureStream
{
    private readonly IWindowsCaptureNative _native;
    private readonly CaptureTarget _target;
    private readonly WinStreamOptions _options;
    private readonly SessionDucker? _ducker;
    private readonly TimeProvider _time;
    private readonly ILogger _log;
    private readonly Action? _onDisposed;

    private readonly object _gate = new();      // _loopback, the tail
    private IWinLoopback? _loopback;
    private uint _pid;                          // the app's root process, or this process for the whole system
    private float[] _tail = new float[1 << 15];
    private int _tailHead, _tailCount;

    private long _startedAt, _lastAppCheck, _lastPlayingCheck;
    private bool _playing = true;
    private bool _noCallbacksRaised, _silenceRaised, _quitRaised, _reopenRaised, _systemNoteRaised;
    private bool _stopped = true, _disposed;
    private Thread? _monitor;
    private readonly ManualResetEventSlim _stopMonitor = new(false);

    /// <summary>Opens the capture (it does not start). Throws <see cref="InvalidOperationException"/> when Windows refuses or the app plays nothing.</summary>
    public WindowsLoopbackStream(IWindowsCaptureNative native, CaptureTarget target, CaptureOptions options, WinStreamOptions? streamOptions = null,
        SessionDucker? ducker = null, TimeProvider? time = null, ILogger? log = null, Action? onDisposed = null)
    {
        _native = native;
        _onDisposed = onDisposed;
        _target = target;
        _options = streamOptions ?? new WinStreamOptions();
        _ducker = options.MuteSource && target.Kind == CaptureKind.App ? ducker : null;
        _time = time ?? TimeProvider.System;
        _log = log ?? NullLogger.Instance;
        _pid = IsApp ? FindApp()?.Root ?? throw new InvalidOperationException($"{_target.DisplayName} is not playing audio right now.")
                     : (uint)_options.OwnPid;
        _loopback = _native.Open(_pid, exclude: !IsApp);
    }

    /// <inheritdoc />
    public AudioFormat Format => new(44100, 2);

    /// <inheritdoc />
    public event Action<CaptureEvent>? Changed;

    private bool IsApp => _target.Kind == CaptureKind.App;

    private WinApp? FindApp() => WindowsAppGroups.Find(_native, _options.OwnPid, _target.Id);

    // ----------------------------------------------------------------------------------------- start, stop

    /// <inheritdoc />
    public void Start()
    {
        IWinLoopback loopback;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            loopback = _loopback ??= _native.Open(_pid, exclude: !IsApp); // started again after a stop
            _stopped = false;
        }
        if (_ducker is not null && FindApp() is { } app) TurnDown(loopback, app.SessionPids, force: true);
        loopback.Start();
        _startedAt = _time.GetTimestamp();
        _lastAppCheck = _startedAt;
        if (!IsApp && !_systemNoteRaised)
        {
            _systemNoteRaised = true;
            Raise(CaptureEventKind.FormatChanged,
                "Windows keeps playing the original sound while the whole system is captured. Capture one app instead to have Stem Splitter turn it down.");
        }
        if (_options.RunMonitor) StartMonitor();
    }

    /// <inheritdoc />
    public void Stop()
    {
        IWinLoopback? loopback;
        lock (_gate)
        {
            if (_stopped) return;
            _stopped = true;
            loopback = _loopback;
        }
        StopMonitor();
        if (loopback is not null)
        {
            try { loopback.Stop(); }
            catch (Exception ex) { _log.LogDebug(ex, "stopping the loopback"); }
            lock (_gate) Drain(loopback); // what the ring still holds stays readable, at the gain it was captured with
        }
        // Only after the capture has stopped: audio at the original level must never meet the raised gain.
        _ducker?.RestoreAll();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        Stop();
        IWinLoopback? loopback;
        lock (_gate)
        {
            loopback = _loopback;
            _loopback = null;
        }
        loopback?.Dispose();
        _stopMonitor.Dispose();
        _onDisposed?.Invoke();
    }

    private void StartMonitor()
    {
        if (_monitor is not null) return;
        _stopMonitor.Reset();
        _monitor = new Thread(() =>
        {
            while (!_stopMonitor.Wait(_options.PollEvery))
            {
                try { Poll(); }
                catch (Exception ex) { _log.LogWarning(ex, "capture monitor"); }
            }
        })
        { IsBackground = true, Name = "stem-capture-monitor" };
        _monitor.Start();
    }

    private void StopMonitor()
    {
        var monitor = _monitor;
        if (monitor is null) return;
        _stopMonitor.Set();
        if (monitor != Thread.CurrentThread) monitor.Join(TimeSpan.FromSeconds(5));
        _monitor = null;
    }

    // ----------------------------------------------------------------------------------------------- read

    /// <inheritdoc />
    public int Read(Span<float> interleaved)
    {
        int want = interleaved.Length & ~1;
        if (want == 0) return 0;
        lock (_gate)
        {
            int got = TakeTail(interleaved[..want]);
            if (got < want && _loopback is { } loopback && !_stopped) got += loopback.Read(interleaved[got..want]);
            return got;
        }
    }

    private int TakeTail(Span<float> dest)
    {
        int n = Math.Min(dest.Length, _tailCount) & ~1;
        for (int i = 0; i < n; i++) dest[i] = _tail[(_tailHead + i) % _tail.Length];
        _tailHead = (_tailHead + n) % _tail.Length;
        _tailCount -= n;
        return n;
    }

    private void Drain(IWinLoopback loopback)
    {
        var chunk = new float[8192];
        for (int safety = 0; safety < 64; safety++)
        {
            int got = loopback.Read(chunk);
            if (got <= 0) break;
            if (_tailCount + got > _tail.Length)
            {
                var bigger = new float[Math.Max(_tail.Length * 2, _tailCount + got)];
                for (int i = 0; i < _tailCount; i++) bigger[i] = _tail[(_tailHead + i) % _tail.Length];
                _tail = bigger;
                _tailHead = 0;
            }
            for (int i = 0; i < got; i++) _tail[(_tailHead + _tailCount + i) % _tail.Length] = chunk[i];
            _tailCount += got;
        }
    }

    // --------------------------------------------------------------------------------------- the monitor

    /// <summary>
    /// One look at the capture: reopen it if Windows stopped it, follow the app, keep it turned down, then check that audio
    /// is arriving. Called by the monitor thread every <see cref="WinStreamOptions.PollEvery"/>; tests call it directly.
    /// </summary>
    internal void Poll()
    {
        IWinLoopback? loopback;
        lock (_gate) loopback = _stopped ? null : _loopback;
        if (loopback is null) return;
        long now = _time.GetTimestamp();

        if ((loopback.PollEvents() & WinLoopbackEvents.Stopped) != 0)
        {
            Reopen(_pid, "The output device changed; the capture carries on.", CaptureEventKind.DeviceChanged);
            return;
        }
        if (IsApp && _time.GetElapsedTime(_lastAppCheck, now) >= _options.AppCheckEvery)
        {
            _lastAppCheck = now;
            FollowApp(loopback);
        }
        CheckHealth(loopback, now);
    }

    /// <summary>The app quit, came back as a new process tree, or opened a session that is not turned down yet.</summary>
    private void FollowApp(IWinLoopback loopback)
    {
        WinApp? app;
        bool rootAlive;
        try
        {
            app = FindApp();
            rootAlive = _native.ListProcesses().Any(p => p.Pid == _pid);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            _log.LogDebug(ex, "listing the app's processes");
            return;
        }
        _playing = app?.Playing ?? false;

        if (!rootAlive)
        {
            if (!_quitRaised)
            {
                _quitRaised = true;
                Raise(CaptureEventKind.SourceQuit, $"{_target.DisplayName} quit. The capture carries on when it plays again; stop the capture to leave live mode.");
            }
            if (app is null) return;
            // It is back, as a new tree: point the capture at it.
            if (Reopen(app.Root, $"{_target.DisplayName} is playing again; the capture carries on.", CaptureEventKind.FormatChanged))
                _quitRaised = false;
            return;
        }
        if (app is not null && _ducker is not null) TurnDown(loopback, app.SessionPids, force: false);
    }

    private void TurnDown(IWinLoopback loopback, IReadOnlyList<uint> pids, bool force)
    {
        bool changed = _ducker!.Ensure(pids);
        if (changed || force) loopback.SetGain(1f / SessionDucker.Level, _options.DuckSettle);
    }

    /// <summary>Replaces the loopback with a new one on <paramref name="pid"/>; true when that worked.</summary>
    private bool Reopen(uint pid, string sentence, CaptureEventKind kind)
    {
        IWinLoopback fresh;
        try
        {
            fresh = _native.Open(pid, exclude: !IsApp);
            if (_ducker is not null) fresh.SetGain(1f / SessionDucker.Level, _options.DuckSettle);
            fresh.Start();
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            _log.LogWarning(ex, "reopening the capture");
            if (!_reopenRaised)
            {
                _reopenRaised = true;
                Raise(CaptureEventKind.SilenceSuspected, $"The capture could not follow the change ({ex.Message}). Trying again.");
            }
            return false;
        }

        IWinLoopback? old;
        lock (_gate)
        {
            if (_stopped || _disposed)
            {
                old = fresh;
            }
            else
            {
                old = _loopback;
                if (old is not null) Drain(old);
                _loopback = fresh;
                _pid = pid;
            }
        }
        if (old is not null)
        {
            try { old.Stop(); } catch (Exception ex) { _log.LogDebug(ex, "stopping the old loopback"); }
            old.Dispose();
        }
        if (ReferenceEquals(old, fresh)) return false;
        if (IsApp && _ducker is not null && FindApp() is { } app) _ducker.Ensure(app.SessionPids);
        _reopenRaised = _noCallbacksRaised = _silenceRaised = false;
        _startedAt = _time.GetTimestamp();
        Raise(kind, sentence);
        return true;
    }

    private void CheckHealth(IWinLoopback loopback, long now)
    {
        var stats = loopback.Stats();
        if (stats.Callbacks == 0)
        {
            if (!_noCallbacksRaised && _time.GetElapsedTime(_startedAt, now) >= _options.NoCallbacksAfter)
            {
                _noCallbacksRaised = true;
                Raise(CaptureEventKind.SilenceSuspected, "No audio is arriving from Windows. Check that an output device is connected and working (Windows Settings, System, Sound).");
            }
            return;
        }
        if (_noCallbacksRaised && !_silenceRaised)
        {
            _noCallbacksRaised = false;
            Raise(CaptureEventKind.FormatChanged, "Audio is arriving; the capture is running.");
        }

        double silent = stats.LastNonzeroNs == 0
            ? _time.GetElapsedTime(_startedAt, now).TotalSeconds
            : Math.Max(0, (stats.NowNs - stats.LastNonzeroNs) / 1e9);
        var limit = IsApp ? _options.AppSilenceAfter : _options.SystemSilenceAfter;
        if (silent >= limit.TotalSeconds)
        {
            if (_silenceRaised || !SourceSaysPlaying(now)) return;
            _silenceRaised = true;
            Raise(CaptureEventKind.SilenceSuspected, IsApp
                ? $"Only silence is arriving from {_target.DisplayName}. It may be paused, or muted in the Windows volume mixer."
                : "Nothing has played for a while. The computer may be quiet, or the sound may be muted in the Windows volume mixer.");
        }
        else if (_silenceRaised)
        {
            _silenceRaised = false;
            Raise(CaptureEventKind.FormatChanged, "Audio is arriving again.");
        }
    }

    /// <summary>Silence is only worth a sentence when the app has a stream running; a quiet system is normal (its limit is longer).</summary>
    private bool SourceSaysPlaying(long now)
    {
        if (!IsApp) return true;
        if (_lastPlayingCheck != 0 && _time.GetElapsedTime(_lastPlayingCheck, now).TotalSeconds < 1) return _playing;
        _lastPlayingCheck = now;
        try { _playing = FindApp()?.Playing ?? false; }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException) { _playing = true; }
        return _playing;
    }

    private void Raise(CaptureEventKind kind, string message)
    {
        _log.LogInformation("capture event {Kind}: {Message}", kind, message);
        try { Changed?.Invoke(new CaptureEvent(kind, message)); }
        catch (Exception ex) { _log.LogError(ex, "a capture event handler failed"); }
    }
}
