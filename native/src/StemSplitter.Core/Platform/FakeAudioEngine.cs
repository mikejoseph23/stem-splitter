namespace StemSplitter.Core.Platform;

/// <summary>
/// An <see cref="IAudioEngine"/> for tests. It plays nothing; it consumes queued frames against a
/// <see cref="ManualClock"/>: whatever time the test advances is converted to frames and drained from the queue, with
/// the stem and master gains applied and levels, the record tap and the playback clock updated. There are no threads and
/// no real time, so tests are deterministic. Gain changes apply immediately (the real engine ramps over about 15 ms).
/// </summary>
public sealed class FakeAudioEngine : IAudioEngine
{
    private readonly object _gate = new();
    private readonly ManualClock _clock;
    private readonly int _capacityFrames;
    private readonly Queue<float> _queue = new();
    private readonly Queue<float> _recordTap = new();
    private readonly Queue<float> _input = new();

    private AudioEngineConfig? _config;
    private float[] _stemGain = Array.Empty<float>();
    private float[] _stemPeak = Array.Empty<float>();
    private float _master = 1f;
    private float _masterPeak;
    private float _monitorPeak;
    private bool _monitorOn;
    private float _monitorGain = 1f;
    private bool _started;
    private DateTimeOffset _lastPump;
    private double _frameRemainder;
    private long _framesPlayed;
    private long _underruns;
    private uint _generation;

    /// <summary>Builds a fake driven by <paramref name="clock"/>. The queue holds <paramref name="capacityFrames"/> frames (default 2 s).</summary>
    public FakeAudioEngine(ManualClock clock, int capacityFrames = 88200)
    {
        _clock = clock;
        _capacityFrames = capacityFrames;
        _lastPump = clock.UtcNow;
    }

    /// <inheritdoc />
    public Capability Output { get; } = Capability.Yes;

    /// <inheritdoc />
    public Capability Monitoring { get; } = Capability.Yes;

    /// <summary>True between <see cref="Start"/> and <see cref="Stop"/>.</summary>
    public bool IsStarted { get { lock (_gate) { return _started; } } }

    /// <inheritdoc />
    public IReadOnlyList<AudioDevice> Devices(DeviceKind kind) => kind == DeviceKind.Output
        ? new[] { new AudioDevice("fake-out", "Fake Output", DeviceKind.Output, true) }
        : new[] { new AudioDevice("fake-in", "Fake Input", DeviceKind.Input, true) };

    /// <inheritdoc />
    public void Open(AudioEngineConfig config)
    {
        if (config.StemCount <= 0) throw new ArgumentOutOfRangeException(nameof(config), "StemCount must be positive.");
        lock (_gate)
        {
            _config = config;
            _stemGain = Enumerable.Repeat(1f, config.StemCount).ToArray();
            _stemPeak = new float[config.StemCount];
            _queue.Clear();
            _recordTap.Clear();
            _framesPlayed = 0;
            _underruns = 0;
            _lastPump = _clock.UtcNow;
            _frameRemainder = 0;
        }
    }

    /// <inheritdoc />
    public void Start()
    {
        lock (_gate)
        {
            RequireOpen();
            Pump();
            _started = true;
            _lastPump = _clock.UtcNow;
        }
    }

    /// <inheritdoc />
    public void Stop()
    {
        lock (_gate)
        {
            Pump();
            _started = false;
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
            foreach (var v in interleaved) _input.Enqueue(v);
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
                return new PlaybackClock(_framesPlayed, _generation, _underruns, 0);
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

    private AudioEngineConfig RequireOpen() =>
        _config ?? throw new InvalidOperationException("Call Open before using the audio engine.");

    /// <summary>Converts the clock time that has passed since the last call into frames and consumes them.</summary>
    private void Pump()
    {
        var now = _clock.UtcNow;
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
            if (_queue.Count < width) { _underruns++; continue; }
            float left = 0, right = 0;
            for (int s = 0; s < stems; s++)
            {
                float l = _queue.Dequeue() * _stemGain[s];
                float r = _queue.Dequeue() * _stemGain[s];
                _stemPeak[s] = Math.Max(_stemPeak[s], Math.Max(Math.Abs(l), Math.Abs(r)));
                left += l;
                right += r;
            }
            left *= _master;
            right *= _master;
            _masterPeak = Math.Max(_masterPeak, Math.Max(Math.Abs(left), Math.Abs(right)));
            _recordTap.Enqueue(left);
            _recordTap.Enqueue(right);
            _framesPlayed++;
        }
    }
}
