using StemSplitter.Core.Localization;
namespace StemSplitter.Core.Platform;

/// <summary>
/// An <see cref="IAudioEngine"/> for tests and the demo mode. It plays nothing; it consumes queued frames against the
/// injected clock (a <see cref="ManualClock"/> in tests, the system clock in the demo): whatever time passes is converted to frames and drained from the queue, with
/// the stem and master gains applied and levels, the record tap and the playback clock updated. There are no threads and
/// no real time, so tests are deterministic. Gain changes apply immediately (the real engine ramps over about 15 ms).
/// At a speed other than 1 each output frame takes <c>speed</c> stem frames on average (the mix of the last one taken
/// is what is "heard"); nothing is held back, so while the stretcher would run (a speed other than 1 or a transpose)
/// <see cref="PlaybackClock.HeldFrames"/> is <see cref="SimulatedHeldFrames"/>. A transpose changes no frames.
/// </summary>
public sealed class FakeAudioEngine : IAudioEngine
{
    /// <summary>The sentence a lost device gives, as the real engine does.</summary>
    public static string LostReason => CoreText.Get("Audio.DeviceLost");

    private readonly object _gate = new();
    private readonly IClock _clock;
    private readonly int _capacityFrames;
    private readonly Queue<float> _queue = new();
    private readonly Queue<float> _recordTap = new();
    private readonly Queue<float> _input = new();
    private readonly Queue<float> _monitorFeed = new();    // what the monitor path plays: the same frames as the raw input tap, as on a duplex device

    private AudioEngineConfig? _config;
    private float[] _stemGain = Array.Empty<float>();
    private float[] _stemPeak = Array.Empty<float>();
    private float _master = 1f;
    private float _masterPeak;
    private float _monitorPeak;
    private bool _monitorOn;
    private float _monitorGain = 1f;
    private bool _started;
    private bool _lost;
    private double _latencySeconds;
    private TimeSpan _startDelay;
    private DateTimeOffset _lastPump;
    private double _frameRemainder;
    private long _framesPlayed;
    private long _underruns;
    private uint _generation;
    private double _speed = 1;
    private double _transpose;
    private double _speedAcc;
    private double _heldFrames;
    private float _lastLeft, _lastRight;

    /// <summary>Builds a fake driven by <paramref name="clock"/>. The queue holds <paramref name="capacityFrames"/> frames (default 2 s).</summary>
    public FakeAudioEngine(IClock clock, int capacityFrames = 88200)
    {
        _clock = clock;
        _capacityFrames = capacityFrames;
        _lastPump = clock.UtcNow;
    }

    /// <inheritdoc />
    public Capability Output
    {
        get { lock (_gate) { return _lost ? Capability.No(LostReason) : Capability.Yes; } }
    }

    /// <inheritdoc />
    public AudioEngineStatus Status
    {
        get { lock (_gate) { return StatusLocked(); } }
    }

    /// <inheritdoc />
    public event Action<AudioEngineStatus>? StatusChanged;

    /// <summary>The output latency the clock reports (default 0, so positions are exact in tests).</summary>
    public double OutputLatencySeconds
    {
        get { lock (_gate) { return _latencySeconds; } }
        set { lock (_gate) { _latencySeconds = value; } }
    }

    /// <summary>
    /// How long a stopped device takes to play its first frame after <see cref="Start"/> (default zero). A real output
    /// device takes 20 to 50 ms; nothing is consumed from the queue until this much clock time has passed.
    /// </summary>
    public TimeSpan StartDelay
    {
        get { lock (_gate) { return _startDelay; } }
        set { lock (_gate) { _startDelay = value < TimeSpan.Zero ? TimeSpan.Zero : value; } }
    }

    /// <summary>
    /// Makes the device go away as an unplugged one does: playback stops, <see cref="Status"/> becomes
    /// <see cref="AudioEngineStatus.Lost"/>, <see cref="Output"/> says so and <see cref="Start"/> throws until the next
    /// <see cref="Open"/>.
    /// </summary>
    public void SimulateDeviceLost()
    {
        AudioEngineStatus before, after;
        lock (_gate)
        {
            before = StatusLocked();
            Pump();
            _lost = true;
            _started = false;
            after = StatusLocked();
        }
        if (before != after) StatusChanged?.Invoke(after);
    }

    /// <inheritdoc />
    public Capability Monitoring { get; } = Capability.Yes;

    /// <inheritdoc />
    public Capability TimeStretch { get; set; } = Capability.Yes;

    /// <summary>The speed last set (1 at first).</summary>
    public double Speed { get { lock (_gate) { return _speed; } } }

    /// <summary>The transpose last set in semitones (0 at first).</summary>
    public double Transpose { get { lock (_gate) { return _transpose; } } }

    /// <summary>What the clock reports as held by the stretcher while it runs: speed not 1 or a transpose (default 0). For tests.</summary>
    public double SimulatedHeldFrames
    {
        get { lock (_gate) { return _heldFrames; } }
        set { lock (_gate) { _heldFrames = value; } }
    }

    /// <inheritdoc />
    public void SetSpeed(double speed)
    {
        if (!double.IsFinite(speed) || speed < 0.25 || speed > 2) throw new ArgumentOutOfRangeException(nameof(speed), speed, "The speed must be between 0.25 and 2.");
        if (speed != 1 && !TimeStretch.Supported) throw new NotSupportedException(TimeStretch.Reason);
        lock (_gate) { Pump(); _speed = speed; }
    }

    /// <inheritdoc />
    public void SetTranspose(double semitones)
    {
        if (!double.IsFinite(semitones) || Math.Abs(semitones) > 24) throw new ArgumentOutOfRangeException(nameof(semitones), semitones, "The transpose must be between -24 and 24 semitones.");
        if (semitones != 0 && !TimeStretch.Supported) throw new NotSupportedException(TimeStretch.Reason);
        lock (_gate) { Pump(); _transpose = semitones; }
    }

    /// <summary>What the engine was last opened with (the devices, the stem count), or null when closed. For tests.</summary>
    public AudioEngineConfig? OpenConfig { get { lock (_gate) { return _config; } } }

    /// <summary>
    /// Makes the monitor path trail the raw input tap by this many frames, as a second input device's ring does: the next
    /// input pushed sounds that much later. Call before pushing input.
    /// </summary>
    public void SimulateMonitorDelay(int frames)
    {
        lock (_gate) { for (int i = 0; i < frames * 2; i++) _monitorFeed.Enqueue(0f); }
    }

    /// <summary>True between <see cref="Start"/> and <see cref="Stop"/>.</summary>
    public bool IsStarted { get { lock (_gate) { return _started; } } }

    /// <summary>What <see cref="Devices"/> lists for outputs.</summary>
    public IReadOnlyList<AudioDevice> OutputDevices { get; init; } = new[] { new AudioDevice("fake-out", "Fake Output", DeviceKind.Output, true) };

    /// <summary>What <see cref="Devices"/> lists for inputs.</summary>
    public IReadOnlyList<AudioDevice> InputDevices { get; init; } = new[] { new AudioDevice("fake-in", "Fake Input", DeviceKind.Input, true) };

    /// <summary>
    /// The most frames the record tap keeps when nobody reads it; older frames are dropped first, as a ring would. Null
    /// (the default) keeps everything, so a test can read all of it; a fake that runs on real time sets a limit.
    /// </summary>
    public int? RecordTapLimitFrames { get; init; }

    /// <summary>Frames waiting in the record tap (for tests).</summary>
    public int RecordTapFrames
    {
        get { lock (_gate) { Pump(); return _recordTap.Count / 2; } }
    }

    /// <inheritdoc />
    public IReadOnlyList<AudioDevice> Devices(DeviceKind kind) => kind == DeviceKind.Output ? OutputDevices : InputDevices;

    /// <inheritdoc />
    public void Open(AudioEngineConfig config)
    {
        if (config.StemCount <= 0) throw new ArgumentOutOfRangeException(nameof(config), "StemCount must be positive.");
        AudioEngineStatus before, after;
        lock (_gate)
        {
            before = StatusLocked();
            _lost = false;
            _started = false;
            _config = config;
            _stemGain = Enumerable.Repeat(1f, config.StemCount).ToArray();
            _stemPeak = new float[config.StemCount];
            _queue.Clear();
            _recordTap.Clear();
            _framesPlayed = 0;
            _underruns = 0;
            _lastPump = _clock.UtcNow;
            _frameRemainder = 0;
            after = StatusLocked();
        }
        if (before != after) StatusChanged?.Invoke(after);
    }

    /// <inheritdoc />
    public void Start()
    {
        AudioEngineStatus before, after;
        lock (_gate)
        {
            if (_lost) throw new InvalidOperationException(LostReason);
            RequireOpen();
            before = StatusLocked();
            Pump();
            if (!_started) _lastPump = _clock.UtcNow + _startDelay; // nothing plays until the device has started
            _started = true;
            after = StatusLocked();
        }
        if (before != after) StatusChanged?.Invoke(after);
    }

    /// <inheritdoc />
    public void Stop()
    {
        AudioEngineStatus before, after;
        lock (_gate)
        {
            before = StatusLocked();
            Pump();
            _started = false;
            after = StatusLocked();
        }
        if (before != after) StatusChanged?.Invoke(after);
    }

    /// <inheritdoc />
    public void Close()
    {
        AudioEngineStatus before, after;
        lock (_gate)
        {
            before = StatusLocked();
            Pump();
            _started = false;
            _lost = false;
            _config = null;
            _queue.Clear();
            after = StatusLocked();
        }
        if (before != after) StatusChanged?.Invoke(after);
    }

    /// <inheritdoc />
    public void ResetTaps()
    {
        lock (_gate)
        {
            Pump();
            _recordTap.Clear();
            _input.Clear();
            _monitorFeed.Clear();
        }
    }

    /// <inheritdoc />
    public int Write(ReadOnlySpan<float> stemFrames, uint generation)
    {
        lock (_gate)
        {
            var cfg = RequireOpen();
            Pump();
            if (generation != _generation) return 0;
            int width = cfg.StemCount * 2;
            int frames = stemFrames.Length / width;
            int room = _capacityFrames - _queue.Count / width;
            int accepted = Math.Max(0, Math.Min(frames, room));
            for (int i = 0; i < accepted * width; i++) _queue.Enqueue(stemFrames[i]);
            return accepted;
        }
    }

    /// <inheritdoc />
    public void Flush(uint newGeneration)
    {
        lock (_gate)
        {
            Pump();
            _queue.Clear();
            _generation = newGeneration;
            _framesPlayed = 0;
        }
    }

    /// <summary>Frames waiting in the queue (for tests).</summary>
    public int QueuedFrames
    {
        get
        {
            lock (_gate)
            {
                Pump();
                return _config is null ? 0 : _queue.Count / (_config.StemCount * 2);
            }
        }
    }

    /// <inheritdoc />
    public void SetStemGain(int stem, float linear)
    {
        lock (_gate)
        {
            RequireOpen();
            Pump();
            _stemGain[stem] = linear;
        }
    }

    /// <inheritdoc />
    public void SetMasterGain(float linear)
    {
        lock (_gate) { Pump(); _master = linear; }
    }

    /// <inheritdoc />
    public void SetMonitor(bool on, float linear)
    {
        lock (_gate) { Pump(); _monitorOn = on; _monitorGain = linear; }
    }

    /// <summary>Feeds raw input samples (interleaved) as if the input device produced them.</summary>
    public void PushInput(ReadOnlySpan<float> interleaved)
    {
        lock (_gate)
        {
            foreach (var v in interleaved) { _input.Enqueue(v); _monitorFeed.Enqueue(v); }
            if (_monitorOn)
            {
                float peak = 0;
                foreach (var v in interleaved) peak = Math.Max(peak, Math.Abs(v * _monitorGain));
                _monitorPeak = Math.Max(_monitorPeak, peak);
            }
        }
    }

    /// <inheritdoc />
    public void ReadLevels(Span<float> stemPeaks, out float monitorPeak, out float masterPeak)
    {
        lock (_gate)
        {
            Pump();
            int n = Math.Min(stemPeaks.Length, _stemPeak.Length);
            for (int i = 0; i < n; i++) { stemPeaks[i] = _stemPeak[i]; _stemPeak[i] = 0; }
            monitorPeak = _monitorPeak;
            masterPeak = _masterPeak;
            _monitorPeak = 0;
            _masterPeak = 0;
        }
    }

    /// <inheritdoc />
    public PlaybackClock Clock
    {
        get
        {
            lock (_gate)
            {
                Pump();
                return new PlaybackClock(_framesPlayed, _generation, _underruns, _latencySeconds, _speed != 1 || _transpose != 0 ? _heldFrames : 0, _speed);
            }
        }
    }

    /// <inheritdoc />
    public int ReadRecordTap(Span<float> stereoFrames)
    {
        lock (_gate)
        {
            Pump();
            return Drain(_recordTap, stereoFrames);
        }
    }

    /// <inheritdoc />
    public int ReadInput(Span<float> frames)
    {
        lock (_gate) { return Drain(_input, frames); }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static int Drain(Queue<float> source, Span<float> dest)
    {
        int n = Math.Min(dest.Length, source.Count);
        for (int i = 0; i < n; i++) dest[i] = source.Dequeue();
        return n / 2;
    }

    private AudioEngineStatus StatusLocked() =>
        _lost ? AudioEngineStatus.Lost
        : _config is null ? AudioEngineStatus.Closed
        : _started ? AudioEngineStatus.Running
        : AudioEngineStatus.Stopped;

    private AudioEngineConfig RequireOpen() =>
        _config ?? throw new InvalidOperationException("Call Open before using the audio engine.");

    /// <summary>Converts the clock time that has passed since the last call into frames and consumes them.</summary>
    private void Pump()
    {
        var now = _clock.UtcNow;
        if (_started && now < _lastPump) return; // still starting (StartDelay)
        var elapsed = now - _lastPump;
        _lastPump = now;
        if (!_started || _config is null || elapsed <= TimeSpan.Zero) return;

        double exact = elapsed.TotalSeconds * _config.SampleRate + _frameRemainder;
        // Round, not truncate: a TimeSpan is whole 100 ns ticks, so 100 frames of time arrives as 99.997 frames.
        // The signed remainder carries the difference to the next call, so nothing drifts.
        long wanted = (long)Math.Round(exact, MidpointRounding.AwayFromZero);
        _frameRemainder = exact - wanted;

        int stems = _config.StemCount;
        int width = stems * 2;
        for (long f = 0; f < wanted; f++)
        {
            // One input frame per output frame, as the device callback gets them; it sounds only while monitoring is on.
            float inL = 0, inR = 0;
            if (_monitorFeed.Count >= 2) { inL = _monitorFeed.Dequeue(); inR = _monitorFeed.Dequeue(); }
            _speedAcc += _speed;
            int take = (int)_speedAcc;
            _speedAcc -= take;
            if (take == 0)
            {
                // Slower than 1: this output frame still sounds the last stem frame taken.
                float l0 = _lastLeft, r0 = _lastRight;
                if (_monitorOn) { l0 += inL * _monitorGain; r0 += inR * _monitorGain; }
                _recordTap.Enqueue(l0 * _master);
                _recordTap.Enqueue(r0 * _master);
                continue;
            }
            if (_queue.Count < width * take)
            {
                _underruns++;
                if (_monitorOn)
                {
                    // Nothing queued, but you still hear yourself, and it is recorded.
                    _recordTap.Enqueue(inL * _monitorGain * _master);
                    _recordTap.Enqueue(inR * _monitorGain * _master);
                }
                continue;
            }
            float left = 0, right = 0;
            for (int t = 0; t < take; t++)
            {
                left = 0;
                right = 0;
                for (int s = 0; s < stems; s++)
                {
                    float l = _queue.Dequeue() * _stemGain[s];
                    float r = _queue.Dequeue() * _stemGain[s];
                    _stemPeak[s] = Math.Max(_stemPeak[s], Math.Max(Math.Abs(l), Math.Abs(r)));
                    left += l;
                    right += r;
                }
            }
            _lastLeft = left;
            _lastRight = right;
            _framesPlayed += take - 1;
            if (_monitorOn)
            {
                left += inL * _monitorGain;
                right += inR * _monitorGain;
            }
            left *= _master;
            right *= _master;
            _masterPeak = Math.Max(_masterPeak, Math.Max(Math.Abs(left), Math.Abs(right)));
            _recordTap.Enqueue(left);
            _recordTap.Enqueue(right);
            _framesPlayed++;
        }
        if (RecordTapLimitFrames is { } limit)
            while (_recordTap.Count > limit * 2) _recordTap.Dequeue();
    }
}
