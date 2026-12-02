using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Recording;

/// <summary>
/// Records what the audio engine plays: a managed thread empties the engine's post-master tap into a 24-bit, 44.1 kHz
/// stereo WAV file, which is complete and playable at every moment (<see cref="WavWriter"/>).
/// </summary>
/// <remarks>
/// <para><b>Alignment.</b> A performer hears the stems <c>Lo</c> after the mixer made them (output latency) and what they
/// play reaches the mixer <c>Li</c> later still (input latency). So in the post-master tap the performance trails the
/// music it answers by <c>D = Lo + Li</c>. When monitoring was on at the start, the recorder lines the file up as it was
/// performed: it separates the monitor input from the stems and delays the stems by <c>D</c>, leaving the performance
/// where it is.</para>
/// <para>The tap only has the sum <c>R = master * (stems + monitorGain * input)</c>, so the monitor part is rebuilt from
/// the raw input tap, <c>M = master * monitorGain * input</c>, taken <c>m</c> frames back when the monitor path trails
/// the raw input (two devices), and subtracted: <c>file[k] = (R[k - D] - M[k - D]) + M[k]</c>. The raw input and the tap are
/// frame for frame the same on one duplex device, where this is exact for steady gains. It is approximate with two
/// devices (the monitor path resamples to follow the drift) and during a fader move (the shim ramps over 15 ms and this
/// uses the gain it reads at each step); the result says so. The file is <c>D</c> frames longer than the tap, so the
/// last stems are not cut.</para>
/// <para><b>Stopping by itself.</b> A full disk, a write error, a lost audio device or the 4 GiB limit of the WAV format
/// closes the file cleanly (everything recorded stays playable) and reports the reason in the result and the progress.</para>
/// </remarks>
public sealed class Recorder : IDisposable
{
    /// <summary>The sentence for a lost device.</summary>
    public const string DeviceLostSentence = "The audio device was disconnected, so the recording stopped. What was recorded up to then is saved.";

    private const int SampleRate = 44100;
    private const double MaxShiftSeconds = 2;

    private readonly IAudioEngine _audio;
    private readonly IClock _clock;
    private readonly RecorderOptions _options;
    private readonly ILogger _log;
    private readonly Func<string, Stream> _open;
    private readonly object _gate = new();
    private Session? _session;
    private RecordingResult? _last;
    private Thread? _thread;
    private volatile bool _stop;
    private bool _disposed;

    /// <summary>Builds a recorder over the engine's taps.</summary>
    /// <param name="audio">The engine whose post-master tap (and, for alignment, input tap) is read.</param>
    /// <param name="clock">Names the file.</param>
    /// <param name="options">Where to write, how often to read.</param>
    /// <param name="logger">Optional log.</param>
    /// <param name="openFile">How a file is opened for writing (default: a new file, never overwriting one); tests inject failures.</param>
    public Recorder(IAudioEngine audio, IClock clock, RecorderOptions options, ILogger<Recorder>? logger = null, Func<string, Stream>? openFile = null)
    {
        _audio = audio;
        _clock = clock;
        _options = options;
        _log = logger ?? NullLogger<Recorder>.Instance;
        _open = openFile ?? (path => new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 1 << 16));
    }

    /// <summary>Raised on the recording thread (or the caller's, for a manual pump) when recording starts, every second of audio, and when it ends.</summary>
    public event Action<RecordingProgress>? Changed;

    /// <summary>True from <see cref="Start"/> until the recording ends, by <see cref="Stop"/> or by itself.</summary>
    public bool IsRecording
    {
        get { lock (_gate) return _session is { Done: false }; }
    }

    /// <summary>The file of the current recording, or the last one.</summary>
    public string? Path
    {
        get { lock (_gate) return _session?.Path ?? _last?.Path; }
    }

    /// <summary>Seconds of audio in the file of the current recording, or the last one.</summary>
    public double Seconds
    {
        get { lock (_gate) return _session is { } s ? s.Frames / (double)SampleRate : _last?.Seconds ?? 0; }
    }

    /// <summary>The result of the last recording that ended, by request or by itself; null before the first.</summary>
    public RecordingResult? LastResult
    {
        get { lock (_gate) return _last; }
    }

    /// <summary>
    /// Opens the file, drops what the taps hold and starts reading. Returns the path.
    /// </summary>
    /// <exception cref="RecordingException">Already recording, no room, the folder or file cannot be made, or the device is gone.</exception>
    public string Start(RecordRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Session session;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_session is { Done: false } running) throw new RecordingException($"Already recording to {running.Path}.");
            if (_audio.Status == AudioEngineStatus.Lost) throw new RecordingException(_audio.Output.Reason ?? FakeAudioEngine.LostReason);

            string folder = _options.Folder;
            try { Directory.CreateDirectory(folder); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                throw new RecordingException($"The recordings folder {folder} could not be made: {ex.Message}", ex);
            }
            CheckFreeSpace(folder);

            string path = RecordingFileName.Unused(folder, RecordingFileName.For(_clock.UtcNow, _options.TimeZone, request.Label));
            Stream stream;
            WavWriter writer;
            try
            {
                stream = _open(path);
                try { writer = new WavWriter(stream, SampleRate, 2); }
                catch { stream.Dispose(); throw; }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new RecordingException($"The recording file {path} could not be made: {ex.Message}", ex);
            }

            session = new Session(path, writer, request, _options.BlockFrames);
            _audio.ResetTaps();
            _session = session;
            _stop = false;
        }
        _log.LogInformation("recording to {Path}, stems shifted {Shift:F1} ms", session.Path, session.ShiftFrames * 1000.0 / SampleRate);
        // Announce the start before the recording thread exists. The thread announces too, and whichever notifies first
        // wins; if it were the thread, this call could return before anybody had been told a recording is running.
        Notify(session);
        if (_options.RunThread)
        {
            lock (_gate)
            {
                if (ReferenceEquals(_session, session) && !_stop)
                {
                    _thread = new Thread(Loop) { Name = "recorder", IsBackground = true };
                    _thread.Start();
                }
            }
        }
        return session.Path;
    }

    /// <summary>
    /// Reads what the taps hold and writes it. The recording thread calls this every <see cref="RecorderOptions.PollInterval"/>;
    /// a recorder built with <see cref="RecorderOptions.RunThread"/> off is driven by calling it.
    /// </summary>
    public void Pump()
    {
        Session? session;
        lock (_gate) session = _session;
        if (session is null) return;
        lock (session.Gate)
        {
            if (session.Done) return;
            PumpLocked(session, final: false);
        }
        Notify(session);
    }

    /// <summary>
    /// Stops recording: reads what is left, writes the last of the shifted stems, completes the file and returns what was
    /// recorded. After a recording that stopped by itself, returns that result. With nothing recording, returns the last
    /// result.
    /// </summary>
    /// <exception cref="RecordingException">No recording has been made.</exception>
    public RecordingResult Stop()
    {
        Session? session;
        Thread? thread;
        lock (_gate)
        {
            session = _session;
            thread = _thread;
            _thread = null;
        }
        if (session is null) return _last ?? throw new RecordingException("There is no recording to stop.");
        _stop = true;
        if (thread is not null && thread != Thread.CurrentThread) thread.Join(TimeSpan.FromSeconds(10));
        lock (session.Gate)
        {
            if (!session.Done) PumpLocked(session, final: true);
            if (!session.Done) Finish(session, error: null);
        }
        Notify(session);
        return _last!;
    }

    /// <summary>Ends a recording that is still running (the file stays playable) and releases the thread.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        try { if (IsRecording) Stop(); }
        catch (Exception ex) when (ex is RecordingException or IOException) { _log.LogWarning(ex, "the recording could not be completed on shutdown"); }
    }

    // ------------------------------------------------------------------------------------------ thread

    private void Loop()
    {
        Session? session;
        lock (_gate) session = _session;
        if (session is null) return;
        while (!_stop)
        {
            try
            {
                lock (session.Gate)
                {
                    if (session.Done) break;
                    PumpLocked(session, final: false);
                }
                Notify(session);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "the recorder failed");
                lock (session.Gate) if (!session.Done) Finish(session, $"The recording stopped because of an unexpected error: {ex.Message}");
                Notify(session);
                break;
            }
            Thread.Sleep(_options.PollInterval);
        }
    }

    // --------------------------------------------------------------------------------------- the work

    /// <summary>One step: drain the taps into the file, then notice a lost device or a full file. Session gate held.</summary>
    private void PumpLocked(Session s, bool final)
    {
        bool lost = _audio.Status == AudioEngineStatus.Lost;
        try
        {
            Drain(s);
            if (final || lost) Tail(s);
        }
        catch (IOException ex)
        {
            Finish(s, DescribeWriteFailure(ex));
            return;
        }
        if (lost)
        {
            Finish(s, DeviceLostSentence);
            return;
        }
        if (s.Frames >= _options.MaxFrames - s.ShiftFrames - _options.BlockFrames && !final)
            Finish(s, "The recording reached the size limit of a WAV file (about four hours) and was stopped. What was recorded is saved.");
    }

    /// <summary>Reads the record tap (then, when aligning, as much of the input tap as those frames need) and writes the mix.</summary>
    private void Drain(Session s)
    {
        while (true)
        {
            int got = _audio.ReadRecordTap(s.R.AsSpan(0, s.Block * 2));
            if (got <= 0) break;
            // The input tap is read after the record tap: in the engine's callback the input is written before the mix, so
            // every input frame the mix used is there by now.
            if (s.Aligned) ReadInput(s, s.K + got - s.MonitorDelayFrames);
            Process(s, s.R.AsSpan(0, got * 2), got, tail: false);
            if (got < s.Block) break;
        }
    }

    /// <summary>After the last tap frame: the last <c>D</c> frames of delayed stems, with any performance that is still arriving.</summary>
    private void Tail(Session s)
    {
        if (!s.Aligned || s.TailDone) return;
        s.TailDone = true;
        long left = s.ShiftFrames;
        Array.Clear(s.R);
        while (left > 0)
        {
            int n = (int)Math.Min(left, s.Block);
            ReadInput(s, s.K + n - s.MonitorDelayFrames);
            Process(s, s.R.AsSpan(0, n * 2), n, tail: true);
            left -= n;
        }
    }

    /// <summary>Reads the input tap until the history holds <paramref name="upTo"/> frames or the tap is empty.</summary>
    private void ReadInput(Session s, long upTo)
    {
        while (s.InputFrames < upTo)
        {
            int want = (int)Math.Min(s.Block, upTo - s.InputFrames);
            int got = _audio.ReadInput(s.I.AsSpan(0, want * 2));
            if (got <= 0) break;
            for (int f = 0; f < got; f++)
            {
                int at = (int)(s.InputFrames % s.HistoryFrames) * 2;
                s.History[at] = s.I[f * 2];
                s.History[at + 1] = s.I[f * 2 + 1];
                s.InputFrames++;
            }
        }
    }

    /// <summary>Turns <paramref name="n"/> tap frames into file frames and writes them.</summary>
    private void Process(Session s, ReadOnlySpan<float> tapFrames, int n, bool tail)
    {
        ReadOnlySpan<float> output;
        if (!s.Aligned)
        {
            output = tapFrames;
            s.K += n;
        }
        else
        {
            var gains = s.Request.Gains?.Invoke() ?? new RecordingGains(1, 0);
            double scale = (double)gains.Master * gains.Monitor;
            var o = s.Out.AsSpan(0, n * 2);
            for (int f = 0; f < n; f++)
            {
                long j = s.K - s.MonitorDelayFrames;           // the input frame the monitor path was playing at tap frame K
                bool have = j >= 0 && j < s.InputFrames;
                int h = have ? (int)(j % s.HistoryFrames) * 2 : 0;
                int d = (int)(s.K % s.ShiftFrames) * 2;
                for (int c = 0; c < 2; c++)
                {
                    double monitor = have ? s.History[h + c] * scale : 0;
                    double stems = tail ? 0 : tapFrames[f * 2 + c] - monitor;
                    double old = s.Delay[d + c];                // the stems from D frames ago
                    s.Delay[d + c] = stems;
                    o[f * 2 + c] = (float)(old + monitor);
                }
                s.K++;
            }
            output = o;
        }
        if (output.Length == 0) return;
        s.Writer.Write(output);
    }

    private void Finish(Session s, string? error)
    {
        s.Done = true;
        try { s.Writer.Dispose(); }
        catch (IOException ex) { _log.LogWarning(ex, "the recording's header could not be completed"); }
        double seconds = s.Writer.Frames / (double)SampleRate;
        var result = new RecordingResult(
            s.Path, seconds, s.Writer.Frames, error, s.Aligned,
            s.Aligned ? s.ShiftFrames / (double)SampleRate : 0, s.Note);
        lock (_gate) _last = result;
        s.Result = result;
        _log.LogInformation("recording ended: {Path}, {Seconds:F1} s{Error}", s.Path, seconds, error is null ? "" : $", {error}");
    }

    private void Notify(Session s)
    {
        RecordingProgress? progress = null;
        lock (s.Gate)
        {
            bool ended = s.Done && !s.EndAnnounced;
            double seconds = s.Writer.Frames / (double)SampleRate;
            if (!s.StartAnnounced) { s.StartAnnounced = true; progress = new RecordingProgress(!s.Done, s.Path, seconds, s.Result?.Error); }
            else if (ended) progress = new RecordingProgress(false, s.Path, seconds, s.Result?.Error);
            else if (!s.Done && seconds - s.LastAnnounced >= _options.ProgressSeconds) progress = new RecordingProgress(true, s.Path, seconds, null);
            if (ended) s.EndAnnounced = true;
            if (progress is not null) s.LastAnnounced = seconds;
        }
        if (progress is null) return;
        try { Changed?.Invoke(progress); }
        catch (Exception ex) { _log.LogError(ex, "a recording change handler failed"); }
    }

    private void CheckFreeSpace(string folder)
    {
        try
        {
            string root = System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(folder)) ?? folder;
            long free = new DriveInfo(root).AvailableFreeSpace;
            if (free < _options.MinFreeBytes)
                throw new RecordingException($"There is not enough free disk space to record ({free / (1024 * 1024)} MB left). Free some space and try again.");
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _log.LogDebug(ex, "free space could not be read for {Folder}", folder); // a share or an unusual mount: try anyway
        }
    }

    /// <summary>The sentence for a write that failed.</summary>
    private static string DescribeWriteFailure(IOException ex)
    {
        // ERROR_DISK_FULL 112 and ERROR_HANDLE_DISK_FULL 39 on Windows, ENOSPC 28 on macOS and Linux.
        int code = ex.HResult & 0xFFFF;
        bool full = code is 112 or 39 or 28 || ex.Message.Contains("space", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("disk is full", StringComparison.OrdinalIgnoreCase);
        return full
            ? "The disk is full, so the recording stopped. What was recorded up to then is saved."
            : $"The recording could not be written ({ex.Message}), so it stopped. What was recorded up to then is saved.";
    }

    // ------------------------------------------------------------------------------------------ state

    /// <summary>Everything one recording needs. Touched only under <see cref="Gate"/>.</summary>
    private sealed class Session
    {
        public Session(string path, WavWriter writer, RecordRequest request, int block)
        {
            Path = path;
            Writer = writer;
            Request = request;
            Block = block;
            var latency = request.Latency;
            double shift = request.Align ? Math.Clamp(latency.RoundTripSeconds, 0, MaxShiftSeconds) : 0;
            ShiftFrames = (long)Math.Round(shift * SampleRate);
            Aligned = request.Align && ShiftFrames > 0;
            MonitorDelayFrames = request.Align ? Math.Max(0, (long)Math.Round(latency.MonitorPathSeconds * SampleRate)) : 0;
            HistoryFrames = (int)(MonitorDelayFrames + ShiftFrames + 3L * block + 16);
            R = new float[block * 2];
            if (Aligned)
            {
                I = new float[block * 2];
                Out = new float[block * 2];
                History = new float[HistoryFrames * 2];
                Delay = new double[ShiftFrames * 2];
            }
            else
            {
                I = [];
                Out = [];
                History = [];
                Delay = [];
            }
            Note = request.Align ? NoteFor(latency, request.Latency.RoundTripSeconds > MaxShiftSeconds) : null;
        }

        public object Gate { get; } = new();
        public string Path { get; }
        public WavWriter Writer { get; }
        public RecordRequest Request { get; }
        public int Block { get; }
        public bool Aligned { get; }
        public long ShiftFrames { get; }
        public long MonitorDelayFrames { get; }
        public int HistoryFrames { get; }
        public float[] R { get; }
        public float[] I { get; }
        public float[] Out { get; }
        public float[] History { get; }
        public double[] Delay { get; }
        public string? Note { get; }

        public long K;                  // tap frames processed
        public long InputFrames;        // input frames read
        public bool TailDone;
        public bool Done;
        public bool StartAnnounced;
        public bool EndAnnounced;
        public double LastAnnounced;
        public RecordingResult? Result;

        /// <summary>Frames in the file so far.</summary>
        public long Frames => Writer.Frames;

        private static string? NoteFor(LatencyReport latency, bool clamped)
        {
            if (clamped) return "The reported latency was longer than two seconds, so the stems were shifted by two seconds only.";
            if (latency.InputSeconds <= 0)
                return "The audio system reported no input latency, so the stems were shifted by the output latency only. If your playing sits early or late against the stems, give the delay yourself (record start --latency-ms).";
            if (!latency.SharedDevice)
                return "Your input is on a different device than the output, so the recorded stems can hold a faint copy of your playing, and the shift counts the input buffer only, not the device's own latency.";
            return null;
        }
    }
}
