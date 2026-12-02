using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Platform;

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
    private bool _retarget;
    private long _rebuildAt;                        // timestamp after which the tap is rebuilt (0 = none)
    private MacTapEvent _rebuildReason;
    private long _lastPlayingCheck;
    private bool _stopped, _disposed;

    private Thread? _monitor;
    private readonly ManualResetEventSlim _stopMonitor = new(false);

    /// <summary>Creates the tap (it does not start). Throws <see cref="InvalidOperationException"/> when the OS refuses or the app has no audio process.</summary>
    public MacTapCaptureStream(IMacCaptureNative native, CaptureTarget target, CaptureOptions options, MacStreamOptions? streamOptions = null,
        TimeProvider? time = null, ILogger? log = null)
    {
        _native = native;
        _target = target;
        _mute = options.MuteSource;
        _options = streamOptions ?? new MacStreamOptions();
        _time = time ?? TimeProvider.System;
        _log = log ?? NullLogger.Instance;
        _tap = CreateTap(out var processes);
        _processes = processes;
        _rate = (int)Math.Round(_tap.Rate);
    }

    /// <inheritdoc />
    public AudioFormat Format => new(_rate, 2);

    /// <inheritdoc />
    public event Action<CaptureEvent>? Changed;

    // --------------------------------------------------------------------------------------------- targets

    private bool IsApp => _target.Kind == CaptureKind.App;

    /// <summary>The processes the tap should be pointed at now, or empty when the app has none.</summary>
    private IReadOnlyList<uint> CurrentProcesses()
    {
        if (IsApp) return MacProcessGroups.Find(_native.ListProcesses(), _options.OwnPid, _target.Id)?.Processes ?? [];
        uint self = _native.SelfProcess();
        return self == 0 ? [] : [self];
    }

    private IMacTap CreateTap(out IReadOnlyList<uint> processes)
    {
        processes = CurrentProcesses();
        if (IsApp && processes.Count == 0) throw new InvalidOperationException($"{_target.DisplayName} is not playing audio right now.");
        return _native.CreateTap(global: !IsApp, processes, _mute);
    }

    // ----------------------------------------------------------------------------------------- start, stop

    /// <inheritdoc />
    public void Start()
    {
        IMacTap tap;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_tap is null)
            {
                _tap = CreateTap(out var processes); // started again after a stop
                _processes = processes;
            }
            tap = _tap;
            _stopped = false;
        }
        _startedAt = _time.GetTimestamp();
        _startReturnedAt = 0;
        _startTask = Task.Run(() =>
        {
            tap.Start();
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
        lock (_gate) tap = _stopped ? null : _tap;
        if (tap is null) return;

        long now = _time.GetTimestamp();
        while (tap.TryPollEvent(out var e))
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
        if (_retarget) RetargetOnce();
        CheckHealth(tap, now);
    }

    private void RetargetOnce()
    {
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

        if (IsApp && wanted.Count == 0)
        {
            if (!_quitRaised)
            {
                _quitRaised = true;
                Raise(CaptureEventKind.SourceQuit, $"{_target.DisplayName} quit. The capture carries on when it plays again; stop the capture to leave live mode.");
            }
            return;
        }
        if (_quitRaised)
        {
            _quitRaised = false;
            Raise(CaptureEventKind.FormatChanged, $"{_target.DisplayName} is playing again; the capture carries on.");
        }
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
                Raise(CaptureEventKind.SilenceSuspected, $"The capture could not follow the change ({ex.Message}). Trying again.");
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
                _adapter = Math.Abs(fresh.Rate - _rate) > 0.5 ? new LinearRateAdapter(fresh.Rate, _rate) : null;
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
                ? $"The output device changed to {device}; the capture carries on."
                : "The output device changed; the capture carries on.");
        }
        else Raise(CaptureEventKind.FormatChanged, "The audio format changed; the capture carries on.");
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
                Raise(CaptureEventKind.SilenceSuspected, faulted.Exception?.GetBaseException().Message ?? "The capture could not start.");
            }
            return;
        }
        if (returnedAt == 0)
        {
            if (!_pendingRaised && sinceStart >= _options.StartWait.TotalSeconds)
            {
                _pendingRaised = true;
                Raise(CaptureEventKind.SilenceSuspected, "Waiting for permission. Allow Stem Splitter to capture audio in the dialog macOS is showing; the capture starts when you do.");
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
                Raise(CaptureEventKind.SilenceSuspected, "No audio is arriving. macOS may be waiting for, or refusing, permission to capture audio (System Settings, Privacy & Security, Screen & System Audio Recording).");
            }
            return;
        }
        if (_noCallbacksRaised && !_silenceRaised)
        {
            _noCallbacksRaised = false;
            _pendingRaised = false;
            Raise(CaptureEventKind.FormatChanged, "Audio is arriving; the capture is running.");
        }

        double silent = stats.NowNs > stats.LastNonzeroNs ? (stats.NowNs - stats.LastNonzeroNs) / 1e9 : 0;
        double limit = (IsApp ? _options.AppSilenceAfter : _options.SystemSilenceAfter).TotalSeconds;
        if (silent >= limit)
        {
            if (_silenceRaised || !SourceSaysPlaying(now)) return;
            _silenceRaised = true;
            Raise(CaptureEventKind.SilenceSuspected, IsApp
                ? $"Only silence is arriving from {_target.DisplayName}. It may be paused, or macOS may be refusing the capture (System Settings, Privacy & Security, Screen & System Audio Recording)."
                : "Nothing has played for a while. The system may be quiet, or macOS may be refusing the capture (System Settings, Privacy & Security, Screen & System Audio Recording).");
        }
        else if (_silenceRaised)
        {
            _silenceRaised = false;
            Raise(CaptureEventKind.FormatChanged, "Audio is arriving again.");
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
