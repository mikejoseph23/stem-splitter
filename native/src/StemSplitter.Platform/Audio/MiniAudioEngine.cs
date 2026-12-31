using System.Runtime.InteropServices;
using System.Text;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Localization;

namespace StemSplitter.Platform.Audio;

/// <summary>
/// Diagnostics from the shim: what the device runs at and what went wrong how often. <see cref="InputLost"/> means a
/// separate input device went away: the monitor and input tap go quiet, the output keeps playing.
/// </summary>
public sealed record AudioEngineStats(
    double DeviceSampleRate,
    double DevicePeriodFrames,
    double InputDeviceSampleRate,
    double InputDevicePeriodFrames,
    double OutputLatencySeconds,
    long Callbacks,
    long CallbackFramesMin,
    long CallbackFramesMax,
    long Underruns,
    long UnderrunFrames,
    double DriftPpm,
    double MonitorFillSeconds,
    double MonitorTargetSeconds,
    long MonitorUnderruns,
    long MonitorOverruns,
    long MonitorResyncs,
    long RecordOverruns,
    long InputOverruns,
    long Reroutes,
    bool Duplex,
    bool InputLost,
    AudioEngineStatus Status);

/// <summary>
/// <see cref="IAudioEngine"/> over <c>libstemaudio</c>, the C shim around miniaudio. The device callback, the stem mixer,
/// the gain ramps, the meters and the monitor path all run in C; this class only fills the stem ring and reads the
/// taps, so the garbage collector can never cause a dropout. A missing or unloadable library is reported through
/// <see cref="Output"/> and <see cref="Monitoring"/>, never by a crash.
/// </summary>
/// <remarks>
/// Thread-safe: every member may be called from any thread. Calls share one lock, held for a copy into or out of a ring
/// or for a device call; the audio thread never takes it. A device call can stall for as long as the OS's sound system
/// does, so what the window reads every frame, <see cref="ReadLevels"/> and <see cref="Clock"/>, never takes the lock
/// either: the shim publishes both with atomics, the handle's reference count keeps the shim's engine alive during a
/// read, and the one value that needs a device call, the output latency, is published by the calls that hold the lock.
/// <see cref="PlaybackClock.Underruns"/> counts episodes: the ring running dry while a generation was playing counts
/// once, however long it stays dry, and queued-but-not-yet-started audio after <see cref="Open"/> or
/// <see cref="Flush"/> never counts. The input tap and the monitor carry stereo frames at 44.1 kHz.
/// </remarks>
public class MiniAudioEngine : IAudioEngine, IDisposable
{
    /// <summary>The reason given when the shim is not built or cannot be loaded.</summary>
    public const string NotBuiltReason = "audio library not built; run native/shim/stemaudio/build.sh";

    /// <summary>The reason given when the shim on disk is an older or newer build than this assembly expects.</summary>
    public const string StaleReason = "audio library is out of date; run native/shim/stemaudio/build.sh";

    /// <summary>The reason given once the open output device has gone away.</summary>
    public static string LostReason => CoreText.Get("Audio.DeviceLost");

    /// <summary>Default stem ring: 2 s at 44.1 kHz, as the fake.</summary>
    public const int DefaultRingFrames = 88200;

    private readonly object _gate = new();
    private readonly StemAudioHandle? _handle;
    private readonly Capability _available;
    private readonly int _ringFrames;
    private readonly IStemAudioDevice _device;
    private AudioEngineConfig? _config;
    private bool _deviceOpen;
    private bool _recordTapOn;
    private bool _inputTapOn;
    private volatile bool _disposed;
    private double _latency;                // seconds; written with the lock held, read without it
    private AudioEngineStatus _lastStatus = AudioEngineStatus.Closed;
    private Timer? _watch;

    /// <summary>How often a device that went away is noticed (the shim has no callback into managed code).</summary>
    internal const int WatchPeriodMs = 200;

    /// <summary>Loads the shim. Never throws: a missing library shows up in <see cref="Output"/>.</summary>
    public MiniAudioEngine() : this(StemAudioNative.sa_abi_version, DefaultRingFrames) { }

    /// <summary>Loads the shim through <paramref name="abiProbe"/> (tests pass one that throws) with a stem ring of <paramref name="ringFrames"/>.</summary>
    /// <remarks>Tests also pass a <paramref name="device"/> whose calls block, or that opens nothing.</remarks>
    internal MiniAudioEngine(Func<int> abiProbe, int ringFrames, IStemAudioDevice? device = null)
    {
        _device = device ?? new StemAudioDevice();
        _ringFrames = ringFrames;
        _available = Probe(abiProbe);
        if (!_available.Supported) return;
        _handle = StemAudioNative.sa_create();
        if (_handle.IsInvalid)
        {
            _handle = null;
            _available = Capability.No(CoreText.Get("Audio.NoBuffers"));
        }
    }

    /// <summary>Checks that the library loads and matches this assembly's view of its ABI.</summary>
    internal static Capability Probe(Func<int> abiProbe)
    {
        try
        {
            if (abiProbe() != StemAudioNative.AbiVersion) return Capability.No(StaleReason);
            if (StemAudioNative.sa_stats_size() != Marshal.SizeOf<StemAudioStats>()) return Capability.No(StaleReason);
            if (StemAudioNative.sa_device_rec_size() != StemAudioNative.DeviceRecordSize) return Capability.No(StaleReason);
            return Capability.Yes;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return Capability.No(NotBuiltReason);
        }
    }

    /// <inheritdoc />
    public Capability Output => _available.Supported && Status == AudioEngineStatus.Lost ? Capability.No(LostReason) : _available;

    /// <inheritdoc />
    public Capability Monitoring => _available;

    /// <inheritdoc />
    /// <remarks>
    /// Raised after <see cref="Open"/>, <see cref="Start"/>, <see cref="Stop"/> and <see cref="Close"/> change the state,
    /// and, while a device is open, within about 200 ms of the OS taking it away (a timer notices; the shim has no
    /// callback into managed code). Always on a thread-pool thread or the caller's thread, never the audio thread, and
    /// never with the engine's lock held.
    /// </remarks>
    public event Action<AudioEngineStatus>? StatusChanged;

    /// <summary>The audio stack miniaudio is using ("Core Audio" on macOS, "WASAPI" on Windows), or "none".</summary>
    public string BackendName
    {
        get { lock (_gate) { return _handle is null || _disposed ? "none" : StemAudioNative.Utf8(StemAudioNative.sa_backend_name(_handle)); } }
    }

    /// <summary>Where the device stands. <see cref="AudioEngineStatus.Lost"/> means it went away; open another.</summary>
    public AudioEngineStatus Status
    {
        get { lock (_gate) { return StatusLocked(); } }
    }

    /// <summary>Device rate, callback sizes, latency, underruns, drift and tap overruns.</summary>
    public AudioEngineStats Stats
    {
        get
        {
            StemAudioStats s = default;
            lock (_gate)
            {
                if (_handle is not null && !_disposed) StemAudioNative.sa_get_stats(_handle, out s);
            }
            return new AudioEngineStats(
                s.DeviceRateOut, s.PeriodFramesOut, s.DeviceRateIn, s.PeriodFramesIn, s.OutputLatencySeconds,
                s.Callbacks, s.CallbackFramesMin, s.CallbackFramesMax, s.Underruns, s.UnderrunFrames,
                s.DriftPpm, s.MonitorFillSeconds, s.MonitorTargetSeconds, s.MonitorUnderruns, s.MonitorOverruns,
                s.MonitorResyncs, s.RecordOverruns, s.InputOverruns, s.Reroutes, s.Duplex != 0, s.InputLost != 0,
                s.State switch
                {
                    StemAudioNative.StateStopped => AudioEngineStatus.Stopped,
                    StemAudioNative.StateRunning => AudioEngineStatus.Running,
                    StemAudioNative.StateLost => AudioEngineStatus.Lost,
                    _ => AudioEngineStatus.Closed,
                });
        }
    }

    /// <summary>Frames waiting in the stem ring.</summary>
    public int QueuedFrames
    {
        get { lock (_gate) { return _handle is null || _disposed ? 0 : StemAudioNative.sa_queued_frames(_handle); } }
    }

    /// <inheritdoc />
    public IReadOnlyList<AudioDevice> Devices(DeviceKind kind)
    {
        lock (_gate)
        {
            if (_handle is null || _disposed) return Array.Empty<AudioDevice>();
            const int capacity = 64;
            var buffer = new byte[capacity * StemAudioNative.DeviceRecordSize];
            int n = _device.List(_handle, kind == DeviceKind.Output ? StemAudioNative.KindOutput : StemAudioNative.KindInput, buffer, capacity);
            if (n <= 0) return Array.Empty<AudioDevice>();
            var list = new List<AudioDevice>(n);
            for (int i = 0; i < n; i++) list.Add(ParseRecord(buffer.AsSpan(i * StemAudioNative.DeviceRecordSize, StemAudioNative.DeviceRecordSize), kind));
            return list;
        }
    }

    /// <summary>Reads one <c>sa_device_rec</c>.</summary>
    internal static AudioDevice ParseRecord(ReadOnlySpan<byte> record, DeviceKind kind)
    {
        string id = CString(record[..StemAudioNative.DeviceIdMax]);
        string name = CString(record.Slice(StemAudioNative.DeviceIdMax, StemAudioNative.DeviceNameMax));
        bool isDefault = BitConverter.ToInt32(record.Slice(StemAudioNative.DeviceIsDefaultOffset, 4)) != 0;
        return new AudioDevice(id, name, kind, isDefault);
    }

    private static string CString(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? bytes : bytes[..end]);
    }

    /// <inheritdoc />
    public void Open(AudioEngineConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        lock (_gate)
        {
            var h = RequireLibrary();
            Configure(h, config);
            int rc = _device.Open(h, config.OutputDeviceId, config.InputDeviceId);
            if (rc != StemAudioNative.Ok)
            {
                _config = null;
                throw new InvalidOperationException(LastError(h));
            }
            _deviceOpen = true;
            Volatile.Write(ref _latency, _device.OutputLatency(h));
            ResetTapsLocked(h);
            _watch ??= new Timer(_ => Watch(), null, WatchPeriodMs, WatchPeriodMs);
        }
        CheckStatus();
    }

    /// <summary>Sets up the mixer and rings with no device, for offline rendering (tests).</summary>
    internal void OpenOffline(AudioEngineConfig config)
    {
        lock (_gate)
        {
            var h = RequireLibrary();
            Configure(h, config);
            ResetTapsLocked(h);
        }
    }

    private void Configure(StemAudioHandle h, AudioEngineConfig config)
    {
        if (config.StemCount <= 0 || config.StemCount > StemAudioNative.MaxStems)
            throw new ArgumentOutOfRangeException(nameof(config), $"StemCount must be between 1 and {StemAudioNative.MaxStems}.");
        if (config.SampleRate != 44100)
            throw new ArgumentOutOfRangeException(nameof(config), "The audio engine runs at 44100 Hz; the device rate is converted for you.");
        if (_deviceOpen)
        {
            _device.Close(h);
            _deviceOpen = false;
        }
        if (config.UnstretchedStem is { } u && (u < 0 || u >= config.StemCount))
            throw new ArgumentOutOfRangeException(nameof(config), "UnstretchedStem must be one of the stems.");
        if (StemAudioNative.sa_configure(h, config.StemCount, _ringFrames) != StemAudioNative.Ok
            || StemAudioNative.sa_set_unstretched_stem(h, config.UnstretchedStem ?? -1) != StemAudioNative.Ok)
            throw new InvalidOperationException(LastError(h));
        _config = config;
    }

    /// <inheritdoc />
    public void Start()
    {
        bool lost = false;
        lock (_gate)
        {
            var h = RequireLibrary();
            if (!_deviceOpen) throw new InvalidOperationException("Call Open before using the audio engine.");
            int rc = _device.Start(h);
            if (rc == StemAudioNative.ErrorLost) lost = true;
            else if (rc != StemAudioNative.Ok) throw new InvalidOperationException(LastError(h));
        }
        CheckStatus();
        if (lost) throw new InvalidOperationException(LostReason);
    }

    /// <inheritdoc />
    public void Stop()
    {
        lock (_gate)
        {
            if (_handle is null || _disposed || !_deviceOpen) return;
            _device.Stop(_handle);
        }
        CheckStatus();
    }

    /// <summary>Closes the device. Queued audio is dropped at the next <see cref="Open"/>.</summary>
    public void Close()
    {
        lock (_gate)
        {
            if (_handle is null || _disposed || !_deviceOpen) return;
            _device.Close(_handle);
            _deviceOpen = false;
            _watch?.Dispose();
            _watch = null;
        }
        CheckStatus();
    }

    /// <summary>
    /// The timer's tick: picks up the latency of a device the OS switched to, and notices one that went away. While a
    /// device call holds the lock it does nothing, so ticks don't pile up on the thread pool behind a stalled one.
    /// </summary>
    private void Watch()
    {
        if (!Monitor.TryEnter(_gate)) return;
        try
        {
            if (_handle is null || _disposed || !_deviceOpen) return;
            Volatile.Write(ref _latency, _device.OutputLatency(_handle));
        }
        finally { Monitor.Exit(_gate); }
        CheckStatus();
    }

    /// <summary>Compares the device state with the last one reported and raises <see cref="StatusChanged"/> when it moved.</summary>
    private void CheckStatus()
    {
        AudioEngineStatus now;
        lock (_gate)
        {
            now = StatusLocked();
            if (now == _lastStatus) return;
            _lastStatus = now;
        }
        try { StatusChanged?.Invoke(now); }
        catch (Exception) { /* a handler's failure must not reach the caller or the timer thread */ }
    }

    private AudioEngineStatus StatusLocked()
    {
        if (_handle is null || _disposed) return AudioEngineStatus.Closed;
        return StemAudioNative.sa_state(_handle) switch
        {
            StemAudioNative.StateStopped => AudioEngineStatus.Stopped,
            StemAudioNative.StateRunning => AudioEngineStatus.Running,
            StemAudioNative.StateLost => AudioEngineStatus.Lost,
            _ => AudioEngineStatus.Closed,
        };
    }

    /// <inheritdoc />
    public int Write(ReadOnlySpan<float> stemFrames, uint generation)
    {
        lock (_gate)
        {
            var (h, cfg) = RequireOpen();
            int frames = stemFrames.Length / (cfg.StemCount * 2);
            if (frames == 0) return 0;
            int rc = StemAudioNative.sa_write(h, ref MemoryMarshal.GetReference(stemFrames), frames, generation);
            return Math.Max(0, rc);
        }
    }

    /// <inheritdoc />
    public void Flush(uint newGeneration)
    {
        lock (_gate)
        {
            if (_handle is null || _disposed) return;
            StemAudioNative.sa_flush(_handle, newGeneration);
        }
    }

    /// <inheritdoc />
    public void SetStemGain(int stem, float linear)
    {
        lock (_gate)
        {
            var (h, cfg) = RequireOpen();
            ArgumentOutOfRangeException.ThrowIfNegative(stem);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(stem, cfg.StemCount);
            StemAudioNative.sa_set_stem_gain(h, stem, Sanitize(linear));
        }
    }

    /// <inheritdoc />
    public void SetMasterGain(float linear)
    {
        lock (_gate)
        {
            if (_handle is null || _disposed) return;
            StemAudioNative.sa_set_master_gain(_handle, Sanitize(linear));
        }
    }

    /// <inheritdoc />
    public Capability TimeStretch
    {
        get
        {
            lock (_gate)
            {
                if (_handle is null || _disposed) return _available.Supported ? Capability.No(CoreText.Get("Player.SpeedUnavailable")) : _available;
                return StemAudioNative.sa_has_stretch(_handle) != 0 ? Capability.Yes : Capability.No(CoreText.Get("Player.SpeedUnavailable"));
            }
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// The shim stretches the summed stem mix with Signalsmith Stretch in the device callback, bypassing it at 1. The speed
    /// is kept across <see cref="Open"/> and <see cref="Close"/>.
    /// </remarks>
    public void SetSpeed(double speed)
    {
        if (!double.IsFinite(speed) || speed < 0.25 || speed > 2) throw new ArgumentOutOfRangeException(nameof(speed), speed, "The speed must be between 0.25 and 2.");
        lock (_gate)
        {
            var h = RequireLibrary();
            int rc = StemAudioNative.sa_set_speed(h, (float)speed);
            if (rc != StemAudioNative.Ok) throw new NotSupportedException(CoreText.Get("Player.SpeedUnavailable"));
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// The same stretcher as <see cref="SetSpeed"/>: the shim runs it whenever the speed is not 1 or the transpose is not 0.
    /// The transpose is kept across <see cref="Open"/> and <see cref="Close"/>.
    /// </remarks>
    public void SetTranspose(double semitones)
    {
        if (!double.IsFinite(semitones) || Math.Abs(semitones) > 24) throw new ArgumentOutOfRangeException(nameof(semitones), semitones, "The transpose must be between -24 and 24 semitones.");
        lock (_gate)
        {
            var h = RequireLibrary();
            int rc = StemAudioNative.sa_set_transpose(h, (float)semitones);
            if (rc != StemAudioNative.Ok) throw new NotSupportedException(CoreText.Get("Player.TransposeUnavailable"));
        }
    }

    /// <inheritdoc />
    public void SetMonitor(bool on, float linear)
    {
        lock (_gate)
        {
            var h = RequireLibrary();
            StemAudioNative.sa_set_monitor(h, on ? 1 : 0, Sanitize(linear));
        }
    }

    private static float Sanitize(float linear) => float.IsFinite(linear) && linear > 0 ? linear : 0f;

    /// <inheritdoc />
    public void ReadLevels(Span<float> stemPeaks, out float monitorPeak, out float masterPeak)
    {
        stemPeaks.Clear();
        monitorPeak = 0;
        masterPeak = 0;
        if (_handle is null || _disposed) return;
        int n = Math.Min(stemPeaks.Length, StemAudioNative.MaxStems);
        float none = 0;
        try { StemAudioNative.sa_read_levels(_handle, ref n == 0 ? ref none : ref MemoryMarshal.GetReference(stemPeaks), n, out monitorPeak, out masterPeak); }
        catch (ObjectDisposedException) { /* disposed since the check: silence */ }
    }

    /// <inheritdoc />
    /// <remarks>The output latency of a device the OS switched to shows within about 200 ms.</remarks>
    public PlaybackClock Clock
    {
        get
        {
            if (_handle is null || _disposed) return default;
            try
            {
                StemAudioNative.sa_get_clock(_handle, out long frames, out uint generation, out long underruns, IntPtr.Zero, out double held, out double speed);
                return new PlaybackClock(frames, generation, underruns, Volatile.Read(ref _latency), held, speed);
            }
            catch (ObjectDisposedException) { return default; }
        }
    }

    /// <inheritdoc />
    /// <remarks>The tap starts filling at <see cref="Open"/>; call <see cref="ResetTaps"/> to drop what it holds before a recording.</remarks>
    public int ReadRecordTap(Span<float> stereoFrames) => ReadTap(StemAudioNative.TapRecord, stereoFrames);

    /// <inheritdoc />
    /// <remarks>Stereo frames at 44.1 kHz (a mono input appears on both channels).</remarks>
    public int ReadInput(Span<float> frames) => ReadTap(StemAudioNative.TapInput, frames);

    /// <summary>Drops whatever the record and input taps hold, so the next read starts now.</summary>
    public void ResetTaps()
    {
        lock (_gate)
        {
            if (_handle is null || _disposed) return;
            ResetTapsLocked(_handle);
        }
    }

    private void ResetTapsLocked(StemAudioHandle h)
    {
        StemAudioNative.sa_enable_tap(h, StemAudioNative.TapRecord, 1);
        StemAudioNative.sa_enable_tap(h, StemAudioNative.TapInput, 1);
        _recordTapOn = _inputTapOn = true;
    }

    private int ReadTap(int which, Span<float> dest)
    {
        int frames = dest.Length / 2;
        if (frames == 0) return 0;
        lock (_gate)
        {
            if (_handle is null || _disposed) return 0;
            bool on = which == StemAudioNative.TapRecord ? _recordTapOn : _inputTapOn;
            if (!on) return 0;
            ref float first = ref MemoryMarshal.GetReference(dest);
            int rc = which == StemAudioNative.TapRecord
                ? StemAudioNative.sa_read_record(_handle, ref first, frames)
                : StemAudioNative.sa_read_input(_handle, ref first, frames);
            return Math.Max(0, rc);
        }
    }

    // ---------------------------------------------------------------- offline hooks (tests)

    /// <summary>Runs the device callback's mix on <c>stereoOut.Length / 2</c> frames with no device.</summary>
    internal void RenderOffline(Span<float> stereoOut, ReadOnlySpan<float> duplexInput = default)
    {
        lock (_gate)
        {
            var h = RequireLibrary();
            int frames = stereoOut.Length / 2;
            if (frames == 0) return;
            int rc;
            if (duplexInput.IsEmpty)
            {
                rc = StemAudioNative.sa_test_render(h, ref MemoryMarshal.GetReference(stereoOut), frames, IntPtr.Zero);
            }
            else
            {
                if (duplexInput.Length < frames * 2) throw new ArgumentException("The duplex input needs as many frames as the output.", nameof(duplexInput));
                rc = StemAudioNative.sa_test_render(h, ref MemoryMarshal.GetReference(stereoOut), frames, ref MemoryMarshal.GetReference(duplexInput));
            }
            if (rc < 0) throw new InvalidOperationException(LastError(h));
        }
    }

    /// <summary>Feeds stereo frames as a second input device would.</summary>
    internal void PushInputOffline(ReadOnlySpan<float> stereo)
    {
        lock (_gate)
        {
            var h = RequireLibrary();
            if (stereo.Length < 2) return;
            StemAudioNative.sa_test_push_input(h, ref MemoryMarshal.GetReference(stereo), stereo.Length / 2);
        }
    }

    /// <summary>Delivers a device event as the OS would.</summary>
    internal void NotifyOffline(int type, bool wantRunning, bool isInput = false)
    {
        lock (_gate) { StemAudioNative.sa_test_notify(RequireLibrary(), type, wantRunning ? 1 : 0, isInput ? 1 : 0); }
    }

    /// <summary>Lost flag for offline tests (no device is open, so <see cref="Status"/> says Closed).</summary>
    internal bool LostOffline
    {
        get { lock (_gate) { return StemAudioNative.sa_test_lost(RequireLibrary()) != 0; } }
    }

    // ---------------------------------------------------------------- helpers

    private StemAudioHandle RequireLibrary()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _handle ?? throw new NotSupportedException(_available.Reason);
    }

    private (StemAudioHandle Handle, AudioEngineConfig Config) RequireOpen()
    {
        var h = RequireLibrary();
        return (h, _config ?? throw new InvalidOperationException("Call Open before using the audio engine."));
    }

    private static string LastError(StemAudioHandle h)
    {
        var msg = StemAudioNative.Utf8(StemAudioNative.sa_last_error(h));
        return msg.Length > 0 ? msg : CoreText.Get("Audio.DeviceFailed");
    }

    /// <summary>Closes the device and frees the shim's engine.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _watch?.Dispose();
            _watch = null;
            // Close the device here: a reader still in the shim frees the engine when it leaves, and must not do this for us.
            if (_handle is not null && _deviceOpen) _device.Close(_handle);
            _deviceOpen = false;
            _handle?.Dispose();
        }
        GC.SuppressFinalize(this);
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
