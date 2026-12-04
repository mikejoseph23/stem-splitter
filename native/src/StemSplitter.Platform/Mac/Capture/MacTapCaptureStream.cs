using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Localization;

namespace StemSplitter.Platform.Mac.Capture;

/// <summary>Timings for <see cref="MacTapCaptureStream"/>. The defaults are the product's; tests shrink them.</summary>
internal sealed record MacStreamOptions
{
    /// <summary>How long <c>Start</c> waits for the OS before it returns and lets the permission prompt finish in the background.</summary>
    public TimeSpan StartWait { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How long after the start returned with no callback at all before the capture says nothing is arriving.</summary>
    public TimeSpan NoCallbacksAfter { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How long an app's tap may deliver only exact zeros, while the app reports output running, before the capture says so.</summary>
    public TimeSpan AppSilenceAfter { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>How long the whole system may deliver only exact zeros before the capture says so (a quiet system is normal, so longer).</summary>
    public TimeSpan SystemSilenceAfter { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Wait after the last device or format event before the tap is rebuilt (one change raises several events).</summary>
    public TimeSpan RebuildSettle { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Wait before a failed rebuild or retarget is tried again.</summary>
    public TimeSpan RetryAfter { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How often the monitor thread looks at the tap.</summary>
    public TimeSpan PollEvery { get; init; } = TimeSpan.FromMilliseconds(100);

    /// <summary>False in tests, which call <see cref="MacTapCaptureStream.Poll"/> themselves.</summary>
    public bool RunMonitor { get; init; } = true;

    /// <summary>The process id of this app (never captured, never part of an app target).</summary>
    public int OwnPid { get; init; } = Environment.ProcessId;
}

/// <summary>
/// A capture of one app or of the whole system through a Core Audio process tap. It owns the tap, keeps it pointed at the
/// right processes, and carries on through what the OS throws at it:
/// <list type="bullet">
/// <item>the output device or the tap's format changes: the tap is rebuilt (after the burst of events settles) and the
/// capture carries on at the original rate, with a short gap, and the user gets a sentence;</item>
/// <item>the app starts new helper processes (a browser tab) or quits and starts again: the tap is retargeted at the app's
/// current processes with no rebuild;</item>
/// <item>the app is open but has not opened audio yet (chosen before pressing play): there is no tap yet, the user is told
/// the capture is waiting for the app to play, and the tap is made the moment any process of the app opens audio. A
/// listener on Core Audio's process list and on the app's own processes says when to look, so nothing is polled but a
/// flag; the app quitting is said plainly;</item>
/// <item>nothing arrives (the permission prompt is up, or the permission is off) or only silence arrives while the app
/// says it is playing: the user gets a sentence, once, and another when audio returns.</item>
/// </list>
/// The permission prompt can hold the OS start call for a long time, so <see cref="Start"/> runs it on a worker thread and
/// returns after <see cref="MacStreamOptions.StartWait"/> either way.
/// </summary>
/// <remarks>
/// A monitor thread polls the tap every 100 ms; <see cref="Read"/> may be called from any other thread. Events are raised
/// on the monitor thread, never from <see cref="Read"/>, so a handler can take locks the pump does not hold.
/// </remarks>
internal sealed class MacTapCaptureStream : ICaptureStream
{
    private readonly IMacCaptureNative _native;
    private readonly CaptureTarget _target;
    private readonly bool _mute;
    private readonly MacStreamOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger _log;
    private readonly int _rate;

    private readonly object _gate = new();      // _tap, _adapter, the tail and the scratch buffers
    private IMacTap? _tap;
    private LinearRateAdapter? _adapter;
    private float[] _tail = new float[1 << 15];
    private int _tailHead, _tailCount;
    private float[] _scratch = [];

    private IReadOnlyList<uint> _processes = [];    // what the tap was last pointed at
    private Task? _startTask;
    private long _startedAt;                        // timestamp when Start was called
    private long _startReturnedAt;                  // timestamp when the OS start call came back (0 = still in it)
    private bool _pendingRaised, _noCallbacksRaised, _silenceRaised, _quitRaised, _startFailureRaised;
    private bool _waitingRaised;                    // "waiting for the app to play" is showing, until sound arrives
    private bool _announced;                        // the app's state at start has been told
    private bool _foundPlaying;                     // the app was playing when its processes were last looked up for a tap
    private IMacWatch? _watch;                      // process-list and exit listener for an app capture, while started
    private long _attachRetryAt;                    // timestamp after which a failed attach is tried again (0 = none)
    private bool _retarget;
    private long _rebuildAt;                        // timestamp after which the tap is rebuilt (0 = none)
    private MacTapEvent _rebuildReason;
    private long _lastPlayingCheck;
    private bool _stopped, _disposed;

    private Thread? _monitor;
    private readonly ManualResetEventSlim _stopMonitor = new(false);

    /// <summary>
    /// Creates the tap (it does not start). An app that has opened no audio yet gets no tap until it does; the stream then
    /// runs at the default output's rate. Throws <see cref="InvalidOperationException"/> when the OS refuses the tap.
    /// </summary>
    public MacTapCaptureStream(IMacCaptureNative native, CaptureTarget target, CaptureOptions options, MacStreamOptions? streamOptions = null,
        TimeProvider? time = null, ILogger? log = null)
    {
        _native = native;
        _target = target;
        _mute = options.MuteSource;
        _options = streamOptions ?? new MacStreamOptions();
        _time = time ?? TimeProvider.System;
        _log = log ?? NullLogger.Instance;
        _tap = TryCreateTap(out var processes);
        _processes = processes;
        _rate = _tap is not null ? (int)Math.Round(_tap.Rate) : WaitingRate();
    }

    /// <summary>The rate a tap made later will most likely run at (the default output's), so no conversion is needed then.</summary>
    private int WaitingRate()
    {
        double rate = 0;
        try { rate = _native.DefaultOutputRate(); }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException) { _log.LogDebug(ex, "reading the output rate"); }
        return rate > 0 ? (int)Math.Round(rate) : 48000;
    }

    private LinearRateAdapter? AdapterFor(IMacTap tap) => Math.Abs(tap.Rate - _rate) > 0.5 ? new LinearRateAdapter(tap.Rate, _rate) : null;

    /// <inheritdoc />
    public AudioFormat Format => new(_rate, 2);

    /// <inheritdoc />
    public event Action<CaptureEvent>? Changed;

    // --------------------------------------------------------------------------------------------- targets

    private bool IsApp => _target.Kind == CaptureKind.App;

    /// <summary>The processes the tap should be pointed at now, or empty when the app has none.</summary>
    private IReadOnlyList<uint> CurrentProcesses()
    {
        if (IsApp)
        {
            var app = MacProcessGroups.Find(_native.ListProcesses(), _options.OwnPid, _target.Id);
            _foundPlaying = app?.Playing ?? false;
            return app?.Processes ?? [];
        }
        uint self = _native.SelfProcess();
        return self == 0 ? [] : [self];
    }

    /// <summary>A tap on what the target is now, or null for an app that has no audio process yet.</summary>
    private IMacTap? TryCreateTap(out IReadOnlyList<uint> processes)
    {
        processes = CurrentProcesses();
        if (IsApp && processes.Count == 0) return null;
        return _native.CreateTap(global: !IsApp, processes, _mute);
    }

    private IMacTap CreateTap(out IReadOnlyList<uint> processes) =>
        TryCreateTap(out processes) ?? throw new InvalidOperationException(CoreText.Format("Capture.AppNotPlaying", _target.DisplayName));

    // ----------------------------------------------------------------------------------------- start, stop

    /// <inheritdoc />
    public void Start()
    {
        IMacTap? tap;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_tap is null)
            {
                _tap = TryCreateTap(out var processes); // started again after a stop, or an app that has opened audio since
                _processes = processes;
                if (_tap is not null) _adapter = AdapterFor(_tap);
            }
            tap = _tap;
            _stopped = false;
        }
        _startedAt = _time.GetTimestamp();
        _startReturnedAt = 0;
        _startTask = null;
        _waitingRaised = _quitRaised = false;
        _announced = tap is not null && _foundPlaying; // an app playing at the start needs no sentence
        _attachRetryAt = 0;
        if (IsApp)
        {
            OpenWatch();
            _retarget = true; // the first look says whether the app is playing, waiting or gone
        }
        if (tap is null)
        {
            // The app has opened no audio yet: nothing to start. The monitor waits for it and makes the tap then.
            if (_options.RunMonitor) StartMonitor();
            return;
        }
        var starting = tap;
        _startTask = Task.Run(() =>
        {
            starting.Start();
            Volatile.Write(ref _startReturnedAt, Math.Max(1, _time.GetTimestamp()));
        });
        bool done;
        try { done = _startTask.Wait(_options.StartWait); }
        catch (AggregateException ex) { throw new InvalidOperationException(ex.GetBaseException().Message, ex.GetBaseException()); }
        if (done) RetargetOnce(); // a whole-system capture learns which process object is its own once audio is running
        if (_options.RunMonitor) StartMonitor();
    }

    /// <inheritdoc />
    public void Stop()
    {
        IMacTap? tap;
        lock (_gate)
        {
            if (_stopped) return;
            _stopped = true;
            tap = _tap;
            if (tap is not null) DrainLocked(tap, _adapter); // what the ring still holds stays readable
            _tap = null;
        }
        StopMonitor();
        _watch?.Dispose();
        _watch = null;
        if (tap is not null)
        {
            try { tap.Stop(); }
            catch (Exception ex) { _log.LogDebug(ex, "stopping the tap"); }
            tap.Dispose(); // releases the mute
        }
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
        _stopMonitor.Dispose();
    }

    private void OpenWatch()
    {
        if (_watch is not null) return;
        try { _watch = _native.Watch(); }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            // The tap's own process-list event still follows an app that already has audio; only waiting is blind.
            _log.LogWarning(ex, "listening for the app's processes");
        }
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
            int got = TakeTailLocked(interleaved[..want]);
            if (got < want && _tap is { } tap) got += ReadTapLocked(tap, _adapter, interleaved[got..want]);
            return got;
        }
    }

    private int TakeTailLocked(Span<float> dest)
    {
        int n = Math.Min(dest.Length, _tailCount) & ~1;
        for (int i = 0; i < n; i++) dest[i] = _tail[(_tailHead + i) % _tail.Length];
        _tailHead = (_tailHead + n) % _tail.Length;
        _tailCount -= n;
        return n;
    }

    private void AppendTailLocked(ReadOnlySpan<float> data)
    {
        if (_tailCount + data.Length > _tail.Length)
        {
            var bigger = new float[Math.Max(_tail.Length * 2, _tailCount + data.Length)];
            for (int i = 0; i < _tailCount; i++) bigger[i] = _tail[(_tailHead + i) % _tail.Length];
            _tail = bigger;
            _tailHead = 0;
        }
        for (int i = 0; i < data.Length; i++) _tail[(_tailHead + _tailCount + i) % _tail.Length] = data[i];
        _tailCount += data.Length;
    }

    private int ReadTapLocked(IMacTap tap, LinearRateAdapter? adapter, Span<float> dest)
    {
        if (adapter is null) return tap.Read(dest);
        int frames = dest.Length / 2;
        int sourceFrames = Math.Max(1, adapter.MaxSourceFrames(frames) - 4);
        if (_scratch.Length < sourceFrames * 2) _scratch = new float[sourceFrames * 2];
        int read = tap.Read(_scratch.AsSpan(0, sourceFrames * 2));
        if (read == 0) return 0;
        var converted = new float[adapter.MaxOutputFrames(read / 2) * 2];
        int written = adapter.Process(_scratch.AsSpan(0, read), converted);
        written = Math.Min(written, dest.Length); // a rare overshoot after a rate change is dropped
        converted.AsSpan(0, written).CopyTo(dest);
        return written & ~1;
    }

    /// <summary>Moves everything the tap's ring holds into the tail, converted to the stream's rate, so it can still be read after the tap is gone.</summary>
    private void DrainLocked(IMacTap tap, LinearRateAdapter? adapter)
    {
        var chunk = new float[8192];
        int safety = 64;
        while (safety-- > 0)
        {
            int got = ReadTapLocked(tap, adapter, chunk);
            if (got <= 0) break;
            AppendTailLocked(chunk.AsSpan(0, got));
        }
    }

    // --------------------------------------------------------------------------------------- the monitor

    /// <summary>
    /// One look at the tap: act on what it reported (rebuild, retarget), then check that audio is arriving. Called by the
    /// monitor thread every <see cref="MacStreamOptions.PollEvery"/>; tests call it directly.
    /// </summary>
    internal void Poll()
    {
        IMacTap? tap;
        lock (_gate)
        {
            if (_stopped || _disposed) return;
            tap = _tap;
        }
        if (tap is null && !IsApp) return;

        long now = _time.GetTimestamp();
        if (_watch is { } watch && watch.Poll() != MacWatchEvents.None) _retarget = true;
        if (_attachRetryAt != 0 && now >= _attachRetryAt)
        {
            _attachRetryAt = 0;
            _retarget = true;
        }
        while (tap is not null && tap.TryPollEvent(out var e))
        {
            switch (e)
            {
                case MacTapEvent.ProcessListChanged:
                    _retarget = true;
                    break;
                case MacTapEvent.DefaultOutputChanged or MacTapEvent.TapFormatChanged or MacTapEvent.AggregateDead or MacTapEvent.RateChanged:
                    _rebuildAt = now + (long)(_options.RebuildSettle.TotalSeconds * _time.TimestampFrequency);
                    if (_rebuildReason != MacTapEvent.DefaultOutputChanged) _rebuildReason = e; // a device change is the more useful sentence
                    break;
            }
        }

        if (_rebuildAt != 0 && now >= _rebuildAt)
        {
            Rebuild();
            return;
        }
        if (_retarget)
        {
            if (IsApp) FollowApp(now);
            else RetargetOnce();
        }
        lock (_gate) tap = _tap; // following the app may have made the tap
        if (tap is not null) CheckHealth(tap, now);
    }

    /// <summary>Points a whole-system tap's exclusion at this app's own process once it has one.</summary>
    private void RetargetOnce()
    {
        if (IsApp) return; // an app is followed by FollowApp, from the monitor
        _retarget = false;
        IMacTap? tap;
        lock (_gate) tap = _tap;
        if (tap is null) return;
        IReadOnlyList<uint> wanted;
        try { wanted = CurrentProcesses(); }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            _log.LogDebug(ex, "listing the processes to retarget");
            return;
        }
        SetProcesses(tap, wanted);
    }

    private void SetProcesses(IMacTap tap, IReadOnlyList<uint> wanted)
    {
        if (wanted.SequenceEqual(_processes)) return;
        try
        {
            tap.SetProcesses(wanted);
            _processes = wanted;
        }
        catch (InvalidOperationException ex)
        {
            _log.LogWarning(ex, "retargeting the tap");
            _retarget = true; // tried again on the next poll
        }
    }

    /// <summary>
    /// Looks at the chosen app after its processes changed (or at the start): makes the tap when the app has opened audio
    /// for the first time, points it at every process the app has now, and tells the user when the app is waiting to play,
    /// has quit, or is back.
    /// </summary>
    private void FollowApp(long now)
    {
        _retarget = false;
        MacApp? app;
        try { app = MacProcessGroups.Find(_native.ListProcesses(), _options.OwnPid, _target.Id); }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            _log.LogDebug(ex, "listing the processes to follow the app");
            return;
        }

        if (app is null)
        {
            // No process of the app has audio open: it is either open and quiet, or gone.
            var running = RunningPids();
            _watch?.WatchExit(running);
            if (running.Count > 0) Waiting();
            else if (!_quitRaised)
            {
                _quitRaised = true;
                _waitingRaised = false;
                Raise(CaptureEventKind.SourceQuit, CoreText.Format("Capture.AppQuit", _target.DisplayName));
            }
            _announced = true;
            return;
        }

        IMacTap? tap;
        lock (_gate) tap = _tap;
        if (tap is null)
        {
            if (!Attach(app.Processes, now)) return;
        }
        else SetProcesses(tap, app.Processes);

        bool back = _quitRaised;
        _quitRaised = false;
        if (back && app.Playing)
        {
            _waitingRaised = false;
            Raise(CaptureEventKind.FormatChanged, CoreText.Format("Capture.AppPlayingAgain", _target.DisplayName));
        }
        else if ((back || !_announced) && !app.Playing) Waiting();
        _announced = true;
    }

    private void Waiting()
    {
        _quitRaised = false;
        if (_waitingRaised) return;
        _waitingRaised = true;
        Raise(CaptureEventKind.SilenceSuspected, CoreText.Format("Capture.WaitingForApp", _target.DisplayName));
    }

    /// <summary>The main processes of the app's running instances, or none when it is not running.</summary>
    private IReadOnlyList<int> RunningPids()
    {
        try { return MacProcessGroups.RunningPids(_native.ListApps(), _options.OwnPid, _target.Id); }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            _log.LogDebug(ex, "listing the running apps");
            return [];
        }
    }

    /// <summary>Makes and starts the tap for an app that has just opened audio. False (and tried again later) when the OS refuses.</summary>
    private bool Attach(IReadOnlyList<uint> processes, long now)
    {
        IMacTap? fresh = null;
        try
        {
            fresh = _native.CreateTap(global: false, processes, _mute);
            fresh.Start(); // the permission was settled before the capture opened; this is the monitor thread, not the pump
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            fresh?.Dispose();
            _log.LogWarning(ex, "making the tap for {App}", _target.DisplayName);
            _attachRetryAt = now + (long)(_options.RetryAfter.TotalSeconds * _time.TimestampFrequency);
            if (!_startFailureRaised)
            {
                _startFailureRaised = true;
                Raise(CaptureEventKind.SilenceSuspected, CoreText.Format("Capture.CouldNotFollow", ex.Message));
            }
            return false;
        }

        bool kept;
        lock (_gate)
        {
            kept = !_stopped && !_disposed;
            if (kept)
            {
                _tap = fresh;
                _adapter = AdapterFor(fresh);
            }
        }
        if (!kept)
        {
            try { fresh.Stop(); } catch (Exception ex) { _log.LogDebug(ex, "stopping a tap made while stopping"); }
            fresh.Dispose();
            return false;
        }
        _log.LogInformation("{App} opened audio; the tap follows it", _target.DisplayName);
        _processes = processes;
        _startFailureRaised = _noCallbacksRaised = _silenceRaised = _pendingRaised = false;
        _startedAt = now;
        Volatile.Write(ref _startReturnedAt, Math.Max(1, _time.GetTimestamp()));
        return true;
    }

    private void Rebuild()
    {
        var reason = _rebuildReason;
        _rebuildAt = 0;
        _rebuildReason = 0;
        IMacTap? fresh = null;
        IReadOnlyList<uint> processes;
        try
        {
            fresh = CreateTap(out processes);
            fresh.Start(); // may block on the permission prompt; this is the monitor thread, not the pump
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            fresh?.Dispose();
            _log.LogWarning(ex, "rebuilding the tap after {Reason}", reason);
            _rebuildAt = _time.GetTimestamp() + (long)(_options.RetryAfter.TotalSeconds * _time.TimestampFrequency);
            _rebuildReason = reason;
            if (!_startFailureRaised)
            {
                _startFailureRaised = true;
                Raise(CaptureEventKind.SilenceSuspected, CoreText.Format("Capture.CouldNotFollow", ex.Message));
            }
            return;
        }

        IMacTap? old;
        lock (_gate)
        {
            if (_stopped || _disposed)
            {
                old = fresh;
                fresh = null;
            }
            else
            {
                old = _tap;
                if (old is not null) DrainLocked(old, _adapter);
                _tap = fresh;
                _adapter = AdapterFor(fresh);
            }
        }
        if (old is not null)
        {
            try { old.Stop(); } catch (Exception ex) { _log.LogDebug(ex, "stopping the old tap"); }
            old.Dispose();
        }
        if (fresh is null) return;

        _processes = processes;
        _startFailureRaised = false;
        _noCallbacksRaised = _silenceRaised = _pendingRaised = false;
        Volatile.Write(ref _startReturnedAt, Math.Max(1, _time.GetTimestamp()));
        if (reason == MacTapEvent.DefaultOutputChanged || reason == MacTapEvent.AggregateDead)
        {
            string device = _native.DefaultOutputName();
            Raise(CaptureEventKind.DeviceChanged, device.Length > 0
                ? CoreText.Format("Capture.OutputChangedTo", device)
                : CoreText.Get("Capture.OutputChanged"));
        }
        else Raise(CaptureEventKind.FormatChanged, CoreText.Get("Capture.FormatChanged"));
    }

    private void CheckHealth(IMacTap tap, long now)
    {
        double sinceStart = _time.GetElapsedTime(_startedAt, now).TotalSeconds;
        long returnedAt = Volatile.Read(ref _startReturnedAt);

        if (_startTask is { IsFaulted: true } faulted)
        {
            if (!_startFailureRaised)
            {
                _startFailureRaised = true;
                Raise(CaptureEventKind.SilenceSuspected, faulted.Exception?.GetBaseException().Message ?? CoreText.Get("Capture.CouldNotStart"));
            }
            return;
        }
        if (returnedAt == 0)
        {
            if (!_pendingRaised && sinceStart >= _options.StartWait.TotalSeconds)
            {
                _pendingRaised = true;
                Raise(CaptureEventKind.SilenceSuspected, CoreText.Get("Capture.Mac.WaitingForPermission"));
            }
            return;
        }

        var stats = tap.Stats();
        if (stats.Callbacks == 0)
        {
            double since = _time.GetElapsedTime(returnedAt, now).TotalSeconds;
            if (!_noCallbacksRaised && since >= _options.NoCallbacksAfter.TotalSeconds)
            {
                _noCallbacksRaised = true;
                Raise(CaptureEventKind.SilenceSuspected, CoreText.Get("Capture.Mac.NoAudio"));
            }
            return;
        }
        if (_noCallbacksRaised && !_silenceRaised)
        {
            _noCallbacksRaised = false;
            _pendingRaised = false;
            Raise(CaptureEventKind.FormatChanged, CoreText.Get("Capture.Running"));
        }

        double silent = stats.NowNs > stats.LastNonzeroNs ? (stats.NowNs - stats.LastNonzeroNs) / 1e9 : 0;
        double limit = (IsApp ? _options.AppSilenceAfter : _options.SystemSilenceAfter).TotalSeconds;
        if (_waitingRaised)
        {
            // Waiting for the app to play: the first sound ends it. Silence is expected until then and is only worth a
            // sentence when the app says it is playing (then the silence report below replaces the waiting one).
            if (stats.Peak > 0)
            {
                _waitingRaised = false;
                Raise(CaptureEventKind.FormatChanged, CoreText.Format("Capture.AppStartedPlaying", _target.DisplayName));
                return;
            }
            if (silent < limit || !SourceSaysPlaying(now)) return;
            _waitingRaised = false;
        }

        if (silent >= limit)
        {
            if (_silenceRaised || !SourceSaysPlaying(now)) return;
            _silenceRaised = true;
            Raise(CaptureEventKind.SilenceSuspected, IsApp
                ? CoreText.Format("Capture.Mac.AppSilence", _target.DisplayName)
                : CoreText.Get("Capture.Mac.SystemSilence"));
        }
        else if (_silenceRaised)
        {
            _silenceRaised = false;
            Raise(CaptureEventKind.FormatChanged, CoreText.Get("Capture.ArrivingAgain"));
        }
    }

    /// <summary>
    /// Silence is only worth a sentence when the source claims to be playing. For an app that is its processes reporting
    /// output; a quiet system is normal, so for the whole system the answer is always yes (its limit is longer).
    /// </summary>
    private bool SourceSaysPlaying(long now)
    {
        if (!IsApp) return true;
        if (_lastPlayingCheck != 0 && _time.GetElapsedTime(_lastPlayingCheck, now).TotalSeconds < 1) return true;
        _lastPlayingCheck = now;
        try { return MacProcessGroups.Find(_native.ListProcesses(), _options.OwnPid, _target.Id)?.Playing ?? false; }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException) { return true; }
    }

    private void Raise(CaptureEventKind kind, string message)
    {
        _log.LogInformation("capture event {Kind}: {Message}", kind, message);
        try { Changed?.Invoke(new CaptureEvent(kind, message)); }
        catch (Exception ex) { _log.LogError(ex, "a capture event handler failed"); }
    }
}
