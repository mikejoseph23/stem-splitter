using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Dsp;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Library;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Core.Localization;

namespace StemSplitter.Core.Live;

/// <summary>Tuning for <see cref="LiveSession"/>.</summary>
public sealed record LiveSessionOptions
{
    /// <summary>
    /// True (the default) starts the pump and worker threads. Tests switch it off and call
    /// <see cref="LiveSession.PumpCapture"/> and <see cref="LiveSession.RunWorker"/> after moving a manual clock.
    /// </summary>
    public bool RunThreads { get; init; } = true;

    /// <summary>How often the pump reads the capture stream.</summary>
    public TimeSpan PumpInterval { get; init; } = TimeSpan.FromMilliseconds(5);

    /// <summary>Seconds kept in memory beyond the delay, for reading a little behind the live edge.</summary>
    public double ExtraRingSeconds { get; init; } = 2.0;

    /// <summary>Clock-drift correction.</summary>
    public DriftOptions Drift { get; init; } = new();

    /// <summary>
    /// A file to write a timing trace to (<see cref="LiveTrace"/>), or null for none. It starts from the
    /// <c>STEM_LIVE_TRACE</c> environment variable, which is how a hardware measurement run turns it on in the app
    /// bundle; tests that build options by hand get none unless they set it.
    /// </summary>
    public string? TracePath { get; init; } = Environment.GetEnvironmentVariable("STEM_LIVE_TRACE");
}

/// <summary>Where a kept session goes when it stops.</summary>
/// <param name="Folder">The growing session folder.</param>
/// <param name="Library">The library the finished session is added to.</param>
/// <param name="Title">The track title.</param>
public sealed record LiveKeep(LiveSessionFolder Folder, StemLibrary Library, string Title);

/// <summary>Counters a session keeps, for the log, the tests and the measurements in M20.</summary>
/// <param name="CapturedSamples">Samples captured (after resampling to 44.1 kHz).</param>
/// <param name="FinalSamples">Samples separated and final.</param>
/// <param name="WindowsRun">Model windows run.</param>
/// <param name="LateWindows">Windows that were not done when their audio was due.</param>
/// <param name="LateFrames">Frames played as silence because they were late.</param>
/// <param name="DriftCorrections">Ratio corrections made for clock drift.</param>
/// <param name="RatioAdjust">The capture resampler's current ratio adjustment (1 is none).</param>
/// <param name="DriftCompensationPpm">The ratio change learned to cancel the drift, in parts per million.</param>
/// <param name="FillErrorSeconds">How far the queue's fill level was from where it settled, at the last look.</param>
/// <param name="WorstFillErrorSeconds">The furthest it has been.</param>
/// <param name="WindowSeconds">Wall time of every window run, in order.</param>
public sealed record LiveSessionStats(
    long CapturedSamples,
    long FinalSamples,
    long WindowsRun,
    long LateWindows,
    long LateFrames,
    int DriftCorrections,
    double RatioAdjust,
    double DriftCompensationPpm,
    double FillErrorSeconds,
    double WorstFillErrorSeconds,
    IReadOnlyList<double> WindowSeconds);

/// <summary>
/// A live capture separated on the fly. A pump reads the capture stream, converts it to stereo 44.1 kHz with
/// <see cref="Resampler"/> and queues it; a worker feeds an <see cref="IncrementalGrid"/>, which runs the model as soon as
/// a window's samples exist, and keeps the final stems in a ring (and, when keeping stems, in a growing session folder).
/// The player reads the stems through <see cref="ILiveFeed"/> at a fixed delay D after their capture: D is the window
/// length plus a compute budget, fixed at start (<see cref="LiveDelay"/>).
/// </summary>
/// <remarks>
/// <para><b>Late inference.</b> A sample that is not final when the player needs it reads as silence and is counted;
/// later samples still play at their own time, so D never grows.</para>
/// <para><b>Clock drift.</b> The player reports its playhead while it follows the live edge; a
/// <see cref="DriftController"/> watches the queue's fill level and nudges the resampler's ratio when it wanders more
/// than 100 ms.</para>
/// <para><b>The model</b> is shared, not owned: nothing else may run it while the session does.</para>
/// </remarks>
public sealed class LiveSession : ILiveFeed, IDisposable
{
    private const int Channels = 2;

    private readonly ICaptureStream _capture;
    private readonly IWindowModel _model;
    private readonly LiveSessionOptions _options;
    private readonly LiveKeep? _keep;
    private readonly ILogger _log;
    private readonly Resampler _resampler;
    private readonly IncrementalGrid _grid;
    private readonly DriftController _drift;
    private readonly LiveTrace? _trace;
    private long _nativeFrames;
    private readonly int _width;
    private readonly int _stride;

    private readonly object _pumpGate = new();
    private readonly ConcurrentQueue<float[]> _queue = new();
    private readonly AutoResetEvent _workReady = new(false);
    private readonly object _workerGate = new();
    private readonly float[] _captureBuffer;
    private float[] _stereo = new float[8192];
    private float[] _resampled = new float[8192];

    // Final stems in memory: sample p lives at frame (p mod capacity).
    private readonly object _ringGate = new();
    private readonly float[] _ring;
    private readonly long _ringFrames;
    private long _final;

    private long _captured;
    private long _lateUpTo;
    private long _lastLateBlock = -1;
    private long _lateWindows;
    private long _lateFrames;
    private readonly List<double> _windowSeconds = new();

    private Thread? _pump;
    private Thread? _worker;
    private volatile bool _stopThreads;
    private bool _started;
    private bool _stopped;
    private string? _error;

    /// <summary>Builds a session. Nothing runs until <see cref="Start"/>.</summary>
    /// <param name="capture">The capture stream; the session starts and stops it and disposes it at the end.</param>
    /// <param name="sourceName">What is captured, by the name the user sees.</param>
    /// <param name="model">The window model (shared, not disposed).</param>
    /// <param name="delay">The fixed delay, from <see cref="LiveDelay"/>.</param>
    /// <param name="keep">Where to keep the stems, or null to keep nothing beyond a short window in memory.</param>
    /// <param name="options">Tuning.</param>
    /// <param name="logger">Log.</param>
    public LiveSession(ICaptureStream capture, string sourceName, IWindowModel model, LiveDelayInfo delay,
        LiveKeep? keep = null, LiveSessionOptions? options = null, ILogger<LiveSession>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(capture);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(delay);
        var format = capture.Format;
        if (format.SampleRate <= 0 || format.Channels <= 0)
            throw new ArgumentException("The capture stream reports no usable format.", nameof(capture));

        _capture = capture;
        _model = model;
        _options = options ?? new LiveSessionOptions();
        _keep = keep;
        _log = logger ?? NullLogger<LiveSession>.Instance;
        SourceName = sourceName;
        Sources = model.Descriptor.Sources.ToArray();
        SampleRate = model.Descriptor.SampleRate;
        Delay = delay;
        DelaySamples = delay.Samples;
        _width = Sources.Count * Channels;
        _stride = WindowGrid.Stride(model.Descriptor.SegmentSamples);

        _resampler = new Resampler(format.SampleRate, SampleRate, Channels);
        _grid = new IncrementalGrid(new TimedModel(model, _windowSeconds), OnFinal);
        _drift = new DriftController(SampleRate, _options.Drift, _log);
        _trace = LiveTrace.Open(_options.TracePath, format.SampleRate, SampleRate, DelaySamples);
        _captureBuffer = new float[4096 * format.Channels];

        _ringFrames = DelaySamples + (long)Math.Ceiling(_options.ExtraRingSeconds * SampleRate);
        _ring = new float[checked((int)(_ringFrames * _width))];
    }

    // ------------------------------------------------------------------------------------------ ILiveFeed

    /// <inheritdoc />
    public string SourceName { get; }

    /// <inheritdoc />
    public IReadOnlyList<string> Sources { get; }

    /// <inheritdoc />
    public int SampleRate { get; }

    /// <summary>The delay and what it was built from.</summary>
    public LiveDelayInfo Delay { get; }

    /// <inheritdoc />
    public long DelaySamples { get; }

    /// <inheritdoc />
    public bool KeepingStems => _keep is not null;

    /// <inheritdoc />
    public long CapturedSamples => Interlocked.Read(ref _captured);

    /// <inheritdoc />
    public long LiveEdge => CapturedSamples - DelaySamples;

    /// <inheritdoc />
    public long OldestAvailable => _keep is not null ? 0 : Math.Max(0, Interlocked.Read(ref _final) - _ringFrames);

    /// <inheritdoc />
    public long LateWindows => Interlocked.Read(ref _lateWindows);

    /// <summary>Samples separated and final so far.</summary>
    public long FinalSamples => Interlocked.Read(ref _final);

    /// <summary>Why the session stopped working (the model failed), or null.</summary>
    public string? Error => Volatile.Read(ref _error);

    /// <summary>Raised once, from the worker thread, when separation fails; the sentence is also in <see cref="Error"/>.</summary>
    public event Action<string>? Failed;

    /// <summary>
    /// Every run of final stems as the grid emits it (stream index, length, planar <c>[S][2][length]</c>), raised on the
    /// worker thread; the span is valid only during the call. For recording and measurement.
    /// </summary>
    public event GridOutput? Separated;

    /// <summary>The capture stream's events (format or device change, source quit, silence), passed on.</summary>
    public event Action<CaptureEvent>? CaptureChanged;

    /// <summary>
    /// The last event the capture raised, or null. An event can arrive before anyone has subscribed (the capture starts
    /// inside <see cref="Start"/>), so whoever shows events reads this once after subscribing.
    /// </summary>
    public CaptureEvent? LastCaptureEvent => _lastCaptureEvent;

    private volatile CaptureEvent? _lastCaptureEvent;

    /// <summary>A copy of the counters.</summary>
    public LiveSessionStats Stats
    {
        get
        {
            double[] times;
            lock (_windowSeconds) times = _windowSeconds.ToArray();
            return new LiveSessionStats(CapturedSamples, FinalSamples, _grid.WindowsRun, LateWindows, Interlocked.Read(ref _lateFrames),
                _drift.Corrections, _drift.Adjust, _drift.LearnedPpm, _drift.FillErrorSeconds, _drift.WorstFillErrorSeconds, times);
        }
    }

    /// <inheritdoc />
    public int Read(long start, Span<float> interleaved, int frames)
    {
        if (frames < 0 || interleaved.Length < frames * _width) throw new ArgumentException("The buffer is too small.", nameof(interleaved));
        var dest = interleaved[..(frames * _width)];
        long end = start + frames;
        int late = 0;
        lock (_ringGate)
        {
            long final = _final;
            long ringFrom = Math.Max(0, final - _ringFrames);

            // [start, 0): before the session began.
            long a = start;
            long b = Math.Min(end, 0);
            if (b > a) dest[..(int)((b - a) * _width)].Clear();

            // [0, ringFrom): only in the session folder, if kept.
            a = Math.Max(start, 0);
            b = Math.Min(end, ringFrom);
            if (b > a)
            {
                var span = dest.Slice((int)((a - start) * _width), (int)((b - a) * _width));
                if (_keep is not null) _keep.Folder.ReadStems(a, span, (int)(b - a));
                else span.Clear();
            }

            // [ringFrom, final): in memory.
            a = Math.Max(start, ringFrom);
            b = Math.Min(end, final);
            for (long p = a; p < b;)
            {
                int at = (int)(p % _ringFrames);
                int run = (int)Math.Min(b - p, _ringFrames - at);
                _ring.AsSpan(at * _width, run * _width).CopyTo(dest.Slice((int)((p - start) * _width)));
                p += run;
            }

            // [final, end): not separated yet.
            a = Math.Max(Math.Max(start, final), 0);
            if (end > a)
            {
                dest.Slice((int)((a - start) * _width), (int)((end - a) * _width)).Clear();
                late = (int)(end - a);
                CountLate(Math.Max(a, _lateUpTo), end);
            }
        }
        return late;
    }

    /// <inheritdoc />
    public void ObserveLivePlayhead(long playhead, bool restarted)
    {
        _trace?.Playhead(playhead, restarted);
        if (restarted) _drift.Restart(playhead);
        _drift.Observe(CapturedSamples, playhead);
    }

    private void CountLate(long from, long to)
    {
        if (to <= from) return;
        _lateUpTo = to;
        Interlocked.Add(ref _lateFrames, to - from);
        for (long block = from / _stride; block <= (to - 1) / _stride; block++)
        {
            if (block <= _lastLateBlock) continue;
            _lastLateBlock = block;
            Interlocked.Increment(ref _lateWindows);
            _log.LogWarning("live window {Window} was not separated in time; its audio plays as silence until it is", block);
        }
    }

    // ------------------------------------------------------------------------------------------ running

    /// <summary>Starts the capture and, unless the options say otherwise, the pump and worker threads.</summary>
    public void Start()
    {
        lock (_pumpGate)
        {
            if (_started) throw new InvalidOperationException("The session was already started.");
            _started = true;
        }
        _capture.Changed += OnCaptureChanged;
        _capture.Start();
        _log.LogInformation(
            "live session started: {Source} at {Rate} Hz, delay {Delay:0.00} s (window {Window:0.00} s + budget {Budget:0.00} s from a {P99:0.000} s window, {Basis}), keeping stems: {Keep}",
            SourceName, _capture.Format.SampleRate, Delay.Seconds, Delay.WindowSeconds, Delay.BudgetSeconds, Delay.WindowP99Seconds, Delay.Basis, KeepingStems);
        if (!_options.RunThreads) return;
        _pump = new Thread(PumpLoop) { Name = "live-capture-pump", IsBackground = true, Priority = ThreadPriority.AboveNormal };
        _worker = new Thread(WorkerLoop) { Name = "live-inference", IsBackground = true };
        _pump.Start();
        _worker.Start();
    }

    /// <summary>
    /// One pump step: reads everything the capture stream has, converts it to stereo 44.1 kHz at the current drift
    /// ratio and queues it for the worker. The pump thread calls this every few milliseconds.
    /// </summary>
    public void PumpCapture()
    {
        lock (_pumpGate)
        {
            if (_stopped) return;
            PumpLocked();
        }
    }

    private void PumpLocked()
    {
        double adjust = _drift.Adjust;
        if (adjust != _resampler.RatioAdjust) _resampler.RatioAdjust = adjust;
        int inChannels = _capture.Format.Channels;
        while (true)
        {
            int floats = _capture.Read(_captureBuffer);
            if (floats <= 0) break;
            int frames = floats / inChannels;
            if (_trace is not null) _trace.Clicks(_captureBuffer.AsSpan(0, floats), inChannels, _nativeFrames);
            _nativeFrames += frames;
            if (_stereo.Length < frames * Channels) _stereo = new float[frames * Channels];
            for (int f = 0; f < frames; f++)
            {
                float l = _captureBuffer[f * inChannels];
                float r = inChannels > 1 ? _captureBuffer[f * inChannels + 1] : l;
                _stereo[f * 2] = l;
                _stereo[f * 2 + 1] = r;
            }
            _resampler.Write(_stereo.AsSpan(0, frames * Channels));
            DrainResampler();
            if (_trace is not null) TracePumped();
            if (floats < _captureBuffer.Length) break;
        }
    }

    private long _lastStatsTick;

    private void TracePumped()
    {
        _trace!.Pump(_nativeFrames, CapturedSamples);
        long now = Stopwatch.GetTimestamp();
        if (now - _lastStatsTick < Stopwatch.Frequency) return;
        _lastStatsTick = now;
        _trace.Stats(_drift.Corrections, _drift.Adjust, _drift.FillErrorSeconds, _grid.WindowsRun, Interlocked.Read(ref _lateWindows));
    }

    private void DrainResampler()
    {
        int bound = _resampler.PendingFramesUpperBound() * Channels;
        if (_resampled.Length < bound) _resampled = new float[bound];
        int got;
        while ((got = _resampler.Read(_resampled)) > 0)
        {
            _queue.Enqueue(_resampled.AsSpan(0, got * Channels).ToArray());
            Interlocked.Add(ref _captured, got);
        }
        _workReady.Set();
    }

    /// <summary>
    /// Feeds everything the pump queued to the grid (running the model for every window that is now complete) and keeps
    /// what it finalizes. The worker thread calls this; returns the frames it fed.
    /// </summary>
    public long RunWorker()
    {
        long fed = 0;
        lock (_workerGate)
        {
            if (_error is not null) return 0;
            try
            {
                while (_queue.TryDequeue(out var block))
                {
                    if (_grid.IsComplete) continue;
                    _keep?.Folder.AppendMix(block);
                    _grid.Push(block);
                    fed += block.Length / Channels;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Fail(ex);
            }
        }
        return fed;
    }

    private void Fail(Exception ex)
    {
        string message = ex is EngineException ? ex.Message : CoreText.Format("Live.SeparationStopped", ex.Message);
        if (Interlocked.CompareExchange(ref _error, message, null) is not null) return;
        _log.LogError(ex, "live separation failed");
        try { Failed?.Invoke(message); }
        catch (Exception handler) { _log.LogError(handler, "a live failure handler failed"); }
    }

    private void OnFinal(long start, int length, ReadOnlySpan<float> stems)
    {
        // The ring and the final count change together, so a reader never takes an overwritten slot for an old sample.
        // A sample that just left the ring is still in the session folder: the folder lags by at most this run, which
        // is shorter than the ring.
        lock (_ringGate)
        {
            for (int f = 0; f < length; f++)
            {
                int at = (int)((start + f) % _ringFrames) * _width;
                for (int k = 0; k < _width; k++) _ring[at + k] = stems[k * length + f];
            }
            Interlocked.Exchange(ref _final, start + length);
        }
        _keep?.Folder.AppendStems(stems, length);
        Separated?.Invoke(start, length, stems);
    }

    private void PumpLoop()
    {
        while (!_stopThreads)
        {
            try { PumpCapture(); }
            catch (Exception ex) { _log.LogError(ex, "the live capture pump failed"); }
            Thread.Sleep(_options.PumpInterval);
        }
    }

    private void WorkerLoop()
    {
        while (!_stopThreads)
        {
            _workReady.WaitOne(TimeSpan.FromMilliseconds(50));
            RunWorker();
        }
    }

    private void OnCaptureChanged(CaptureEvent e)
    {
        _log.LogInformation("capture event: {Kind} {Message}", e.Kind, e.Message);
        _lastCaptureEvent = e;
        try { CaptureChanged?.Invoke(e); }
        catch (Exception ex) { _log.LogError(ex, "a capture event handler failed"); }
    }

    /// <summary>
    /// Ends the session: reads what the capture still holds, stops it, runs the remaining windows (the tail uses the
    /// short-window rule, so a finite capture separates exactly as the file path would), and, when keeping stems,
    /// finalizes the session as a library track and returns it. Returns null when nothing is kept. Safe to call twice.
    /// </summary>
    public TrackInfo? Stop()
    {
        lock (_pumpGate)
        {
            if (_stopped) return null;
            _stopped = true;
        }
        _stopThreads = true;
        _workReady.Set();
        _pump?.Join();
        _worker?.Join();

        lock (_pumpGate)
        {
            if (_started)
            {
                try { PumpLocked(); }
                catch (Exception ex) { _log.LogWarning(ex, "the last capture read failed"); }
                _capture.Stop();
            }
            _resampler.Complete();
            DrainResampler();
        }
        _capture.Changed -= OnCaptureChanged;
        _trace?.Dispose();

        RunWorker();
        lock (_workerGate)
        {
            if (_error is null)
            {
                try { _grid.Complete(); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { Fail(ex); }
            }
        }
        var stats = Stats;
        _log.LogInformation(
            "live session stopped: {Seconds:0.0} s captured, {Windows} windows, {Late} late, {Corrections} drift corrections",
            (double)stats.CapturedSamples / SampleRate, stats.WindowsRun, stats.LateWindows, stats.DriftCorrections);

        if (_keep is null) return null;
        if (_error is not null)
        {
            _log.LogWarning("the session failed, so it is not kept: {Error}", _error);
            _keep.Folder.Delete();
            return null;
        }
        return _keep.Folder.Finalize(_keep.Library, _keep.Title, _model.Descriptor.Id, Sources);
    }

    /// <summary>Stops without keeping anything if <see cref="Stop"/> was not called, and releases the capture stream.</summary>
    public void Dispose()
    {
        bool stopped;
        lock (_pumpGate) stopped = _stopped;
        if (!stopped)
        {
            _stopThreads = true;
            _workReady.Set();
            _pump?.Join();
            _worker?.Join();
            lock (_pumpGate) _stopped = true;
            try { _capture.Stop(); }
            catch (Exception ex) { _log.LogDebug(ex, "capture stop failed"); }
            _keep?.Folder.Delete();
        }
        _capture.Changed -= OnCaptureChanged;
        _trace?.Dispose();
        _capture.Dispose();
        _workReady.Dispose();
    }

    /// <summary>Times every window on the wall clock (for the p50 and p99 a session reports).</summary>
    private sealed class TimedModel(IWindowModel inner, List<double> times) : IWindowModel
    {
        public ModelDescriptor Descriptor => inner.Descriptor;

        public void Infer(ReadOnlySpan<float> mix, Span<float> stems)
        {
            long t0 = Stopwatch.GetTimestamp();
            inner.Infer(mix, stems);
            double seconds = Stopwatch.GetElapsedTime(t0).TotalSeconds;
            lock (times) times.Add(seconds);
        }

        public void Dispose() { }
    }
}
