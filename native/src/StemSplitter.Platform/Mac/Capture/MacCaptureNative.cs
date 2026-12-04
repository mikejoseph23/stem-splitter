using System.Runtime.InteropServices;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Localization;

namespace StemSplitter.Platform.Mac.Capture;

/// <summary>One Core Audio process object, as the shim lists it.</summary>
/// <param name="ObjectId">The Core Audio process object (what a tap is given).</param>
/// <param name="Pid">The process id.</param>
/// <param name="OwnedByUser">True when the process runs as the current user (other users' sessions show up in the list).</param>
/// <param name="RunningOutput">True while the process has output running.</param>
/// <param name="BundleId">Core Audio's bundle id for the process (a helper has its own), or empty.</param>
/// <param name="AppId">What groups processes into one app: the owning app's bundle id, or the executable's name.</param>
/// <param name="AppName">What the user sees.</param>
internal sealed record MacProcess(uint ObjectId, int Pid, bool OwnedByUser, bool RunningOutput, string BundleId, string AppId, string AppName);

/// <summary>A running app of the current user, whether or not it has opened audio (see <c>sc_list_apps</c>).</summary>
/// <param name="Pid">The app's main process.</param>
/// <param name="AppId">The app's bundle id, as <see cref="MacProcess.AppId"/> gives it for the app's processes.</param>
/// <param name="AppName">What the user sees.</param>
internal sealed record MacRunningApp(int Pid, string AppId, string AppName);

/// <summary>What a <see cref="IMacWatch"/> saw since it was last asked.</summary>
[Flags]
internal enum MacWatchEvents
{
    /// <summary>Nothing.</summary>
    None = 0,

    /// <summary>A process opened or closed audio.</summary>
    ProcessListChanged = 1,

    /// <summary>One of the watched processes exited.</summary>
    Exited = 2,
}

/// <summary>
/// Listens, with no tap, for Core Audio's process list to change and for chosen processes to exit. The listeners set flags;
/// <see cref="Poll"/> reads and clears them. Disposing removes the listeners.
/// </summary>
internal interface IMacWatch : IDisposable
{
    /// <summary>Replaces the processes whose exit is reported.</summary>
    void WatchExit(IReadOnlyList<int> pids);

    /// <summary>What happened since the last call.</summary>
    MacWatchEvents Poll();
}

/// <summary>What happened to a tap that its owner has to act on.</summary>
internal enum MacTapEvent
{
    /// <summary>The default output device changed.</summary>
    DefaultOutputChanged = 1,

    /// <summary>The tap's format changed.</summary>
    TapFormatChanged = 2,

    /// <summary>The aggregate device behind the tap died.</summary>
    AggregateDead = 3,

    /// <summary>A process started or stopped using audio.</summary>
    ProcessListChanged = 4,

    /// <summary>The aggregate device's sample rate changed.</summary>
    RateChanged = 5,

    /// <summary>The IO callback ran late (informational).</summary>
    Overload = 6,
}

/// <summary>Counters from the IO callback. All times are one monotonic clock in nanoseconds.</summary>
internal readonly record struct MacTapStats(
    ulong Callbacks,
    ulong ZeroCallbacks,
    ulong FramesTotal,
    ulong OverrunFrames,
    ulong NowNs,
    ulong LastCallbackNs,
    ulong LastNonzeroNs,
    float Peak,
    bool Running);

/// <summary>One tap and its aggregate device. Made by <see cref="IMacCaptureNative.CreateTap"/>; disposing destroys both and releases the mute.</summary>
internal interface IMacTap : IDisposable
{
    /// <summary>The ring's sample rate; the ring is stereo.</summary>
    double Rate { get; }

    /// <summary>Starts the IO. Blocks while the permission prompt is up, so never call it from a UI thread.</summary>
    /// <exception cref="InvalidOperationException">The OS refused; the message says why.</exception>
    void Start();

    /// <summary>Stops the IO (the tap and the mute stay until it is disposed).</summary>
    void Stop();

    /// <summary>Reads interleaved stereo floats from the ring; returns the floats read. Non-blocking.</summary>
    int Read(Span<float> stereo);

    /// <summary>Replaces the process list while the tap runs (the tapped processes, or for a whole-system tap the excluded ones).</summary>
    void SetProcesses(IReadOnlyList<uint> processes);

    /// <summary>The oldest pending event, if any.</summary>
    bool TryPollEvent(out MacTapEvent e);

    /// <summary>The IO callback's counters.</summary>
    MacTapStats Stats();
}

/// <summary>
/// What the macOS capture provider needs from the capture shim. The real one is <see cref="MacCaptureNative"/>; tests give the
/// provider a fake, so the logic (grouping apps, retargeting, rebuilding, silence) runs without a tap or a permission.
/// </summary>
internal interface IMacCaptureNative
{
    /// <summary>Whether the library loaded, and when it did not, a sentence saying what to do.</summary>
    Capability Availability { get; }

    /// <summary>Core Audio's process objects with their names.</summary>
    IReadOnlyList<MacProcess> ListProcesses();

    /// <summary>The running apps of the current user, playing or not (one entry per running instance).</summary>
    IReadOnlyList<MacRunningApp> ListApps();

    /// <summary>The default system output's rate (the rate a new tap runs at), or 0 when there is no output.</summary>
    double DefaultOutputRate();

    /// <summary>Starts listening for process-list changes and process exits.</summary>
    /// <exception cref="InvalidOperationException">The listener could not be added.</exception>
    IMacWatch Watch();

    /// <summary>This process's own object, or 0 while it has opened no audio yet.</summary>
    uint SelfProcess();

    /// <summary>The name of the default output device, for sentences.</summary>
    string DefaultOutputName();

    /// <summary>Creates a tap. Never blocks.</summary>
    /// <param name="global">True for the whole system except <paramref name="processes"/>; false for just <paramref name="processes"/>.</param>
    /// <param name="processes">Process objects.</param>
    /// <param name="mute">Silence the source while the tap is read.</param>
    /// <exception cref="InvalidOperationException">The OS refused; the message says why.</exception>
    IMacTap CreateTap(bool global, IReadOnlyList<uint> processes, bool mute);

    /// <summary>The system-audio permission as the OS reports it (it has no public check).</summary>
    PermissionState SystemAudioState();

    /// <summary>The microphone permission.</summary>
    PermissionState MicrophoneState();

    /// <summary>Asks for the microphone (shows the prompt when not determined) and waits for the answer.</summary>
    PermissionState RequestMicrophone(TimeSpan timeout);

    /// <summary>Destroys public taps with this app's name whose creating process is gone. Returns how many.</summary>
    int ReapDeadTaps();

    /// <summary>How many public taps carry this app's name.</summary>
    int PublicTapCount();
}

/// <summary>The real <see cref="IMacCaptureNative"/>, over <c>libstemcapture</c>.</summary>
internal sealed class MacCaptureNative : IMacCaptureNative
{
    private const int MaxProcesses = 1024;

    /// <summary>The reason given when the shim is not built or cannot be loaded.</summary>
    internal const string NotBuiltReason = "The capture library is not built. Run native/shim/stemcapture-mac/build.sh.";

    /// <summary>The reason given when the shim on disk is an older or newer build than this assembly expects.</summary>
    internal const string StaleReason = "The capture library is out of date. Run native/shim/stemcapture-mac/build.sh.";

    private readonly Lazy<Capability> _availability = new(Probe);

    /// <inheritdoc />
    public Capability Availability => _availability.Value;

    private static Capability Probe()
    {
        if (!OperatingSystem.IsMacOS()) return Capability.No(CoreText.Get("Capture.Mac.NeedsMac"));
        if (!OperatingSystem.IsMacOSVersionAtLeast(14, 2)) return Capability.No(CoreText.Get("Capture.Mac.NeedsVersion"));
        try
        {
            if (StemCaptureNative.sc_abi_version() != StemCaptureNative.AbiVersion
                || StemCaptureNative.sc_proc_size() != StemCaptureNative.ProcRecordSize
                || StemCaptureNative.sc_stats_size() != StemCaptureNative.StatsSize)
                return Capability.No(StaleReason);
            return Capability.Yes;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return Capability.No(NotBuiltReason);
        }
    }

    private void Require()
    {
        if (!Availability.Supported) throw new NotSupportedException(Availability.Reason);
    }

    /// <inheritdoc />
    public IReadOnlyList<MacProcess> ListProcesses()
    {
        Require();
        var buffer = new byte[MaxProcesses * StemCaptureNative.ProcRecordSize];
        int total = StemCaptureNative.sc_list_processes(buffer, MaxProcesses);
        if (total < 0) throw new InvalidOperationException(CoreText.Get("Capture.Mac.ProcessesNotListed"));
        int count = Math.Min(total, MaxProcesses);
        var result = new List<MacProcess>(count);
        for (int i = 0; i < count; i++)
        {
            int at = i * StemCaptureNative.ProcRecordSize;
            uint id = BitConverter.ToUInt32(buffer, at);
            int pid = BitConverter.ToInt32(buffer, at + 4);
            bool owned = BitConverter.ToInt32(buffer, at + 8) != 0;
            bool output = BitConverter.ToInt32(buffer, at + 20) != 0;
            result.Add(new MacProcess(
                id, pid, owned, output,
                StemCaptureNative.Utf8(buffer, at + StemCaptureNative.ProcBundleOffset, StemCaptureNative.StringMax),
                StemCaptureNative.Utf8(buffer, at + StemCaptureNative.ProcAppIdOffset, StemCaptureNative.StringMax),
                StemCaptureNative.Utf8(buffer, at + StemCaptureNative.ProcAppNameOffset, StemCaptureNative.StringMax)));
        }
        return result;
    }

    /// <inheritdoc />
    public IReadOnlyList<MacRunningApp> ListApps()
    {
        Require();
        var buffer = new byte[MaxProcesses * StemCaptureNative.ProcRecordSize];
        int total = StemCaptureNative.sc_list_apps(buffer, MaxProcesses);
        if (total < 0) throw new InvalidOperationException(CoreText.Get("Capture.Mac.ProcessesNotListed"));
        int count = Math.Min(total, MaxProcesses);
        var result = new List<MacRunningApp>(count);
        for (int i = 0; i < count; i++)
        {
            int at = i * StemCaptureNative.ProcRecordSize;
            result.Add(new MacRunningApp(
                BitConverter.ToInt32(buffer, at + 4),
                StemCaptureNative.Utf8(buffer, at + StemCaptureNative.ProcAppIdOffset, StemCaptureNative.StringMax),
                StemCaptureNative.Utf8(buffer, at + StemCaptureNative.ProcAppNameOffset, StemCaptureNative.StringMax)));
        }
        return result;
    }

    /// <inheritdoc />
    public double DefaultOutputRate()
    {
        Require();
        return StemCaptureNative.sc_default_output_rate();
    }

    /// <inheritdoc />
    public IMacWatch Watch()
    {
        Require();
        IntPtr watch = StemCaptureNative.sc_watch_create();
        if (watch == IntPtr.Zero) throw new InvalidOperationException(CoreText.Get("Capture.Mac.ProcessesNotListed"));
        return new RealWatch(watch);
    }

    /// <inheritdoc />
    public uint SelfProcess()
    {
        Require();
        return StemCaptureNative.sc_self_process();
    }

    /// <inheritdoc />
    public string DefaultOutputName()
    {
        try
        {
            Require();
            var buffer = new byte[256];
            return StemCaptureNative.sc_default_output_name(buffer, buffer.Length) == 0 ? StemCaptureNative.Utf8(buffer) : "";
        }
        catch (Exception ex) when (ex is NotSupportedException or DllNotFoundException or EntryPointNotFoundException)
        {
            return "";
        }
    }

    /// <inheritdoc />
    public IMacTap CreateTap(bool global, IReadOnlyList<uint> processes, bool mute)
    {
        Require();
        var error = new byte[512];
        var ids = processes.ToArray();
        IntPtr tap = StemCaptureNative.sc_tap_create(global ? 1 : 0, ids, ids.Length, mute ? 1 : 0, 0, error, error.Length);
        if (tap == IntPtr.Zero) throw new InvalidOperationException(StemCaptureNative.Utf8(error) is { Length: > 0 } text ? text : CoreText.Get("Capture.NotCreated"));
        return new RealTap(tap);
    }

    /// <inheritdoc />
    public PermissionState SystemAudioState()
    {
        if (!Availability.Supported) return PermissionState.Unsupported;
        return StemCaptureNative.sc_tcc_system_audio() switch
        {
            0 => PermissionState.Granted,
            1 => PermissionState.Denied,
            2 => PermissionState.NotDetermined,
            _ => PermissionState.Unknown,
        };
    }

    /// <inheritdoc />
    public PermissionState MicrophoneState() => Mic(Availability.Supported ? StemCaptureNative.sc_mic_status() : -1);

    /// <inheritdoc />
    public PermissionState RequestMicrophone(TimeSpan timeout) =>
        Mic(Availability.Supported ? StemCaptureNative.sc_mic_request((int)Math.Min(int.MaxValue, timeout.TotalMilliseconds)) : -1);

    private static PermissionState Mic(int code) => code switch
    {
        0 => PermissionState.Granted,
        1 => PermissionState.Denied,
        2 => PermissionState.NotDetermined,
        _ => PermissionState.Unknown,
    };

    /// <inheritdoc />
    public int ReapDeadTaps() => Availability.Supported ? StemCaptureNative.sc_reap(1) : 0;

    /// <inheritdoc />
    public int PublicTapCount() => Availability.Supported ? StemCaptureNative.sc_count_public_taps() : 0;

    private sealed class RealWatch : IMacWatch
    {
        private readonly object _gate = new();
        private IntPtr _watch;

        public RealWatch(IntPtr watch) => _watch = watch;

        public void WatchExit(IReadOnlyList<int> pids)
        {
            var ids = pids.ToArray();
            lock (_gate)
            {
                if (_watch != IntPtr.Zero) StemCaptureNative.sc_watch_pids(_watch, ids, ids.Length);
            }
        }

        public MacWatchEvents Poll()
        {
            lock (_gate) return _watch == IntPtr.Zero ? MacWatchEvents.None : (MacWatchEvents)StemCaptureNative.sc_watch_poll(_watch);
        }

        public void Dispose()
        {
            IntPtr watch;
            lock (_gate)
            {
                watch = _watch;
                _watch = IntPtr.Zero;
            }
            if (watch != IntPtr.Zero) StemCaptureNative.sc_watch_destroy(watch);
        }
    }

    private sealed class RealTap : IMacTap
    {
        private readonly object _gate = new();
        private readonly byte[] _stats = new byte[StemCaptureNative.StatsSize];
        private IntPtr _tap;

        public RealTap(IntPtr tap)
        {
            _tap = tap;
            StemCaptureNative.sc_tap_format(tap, out double rate, out _);
            Rate = rate;
        }

        public double Rate { get; }

        public void Start()
        {
            IntPtr tap;
            lock (_gate) tap = _tap;
            if (tap == IntPtr.Zero) throw new ObjectDisposedException(nameof(RealTap));
            var error = new byte[512];
            // Not under the lock: this blocks while the permission prompt is up, and Dispose must be able to run meanwhile.
            int rc = StemCaptureNative.sc_tap_start(tap, error, error.Length);
            if (rc != 0)
            {
                if (rc == -2) return; // destroyed while it started
                throw new InvalidOperationException(StemCaptureNative.Utf8(error) is { Length: > 0 } text ? text : CoreText.Get("Capture.NotStarted"));
            }
        }

        public void Stop()
        {
            lock (_gate)
            {
                if (_tap != IntPtr.Zero) StemCaptureNative.sc_tap_stop(_tap);
            }
        }

        public int Read(Span<float> stereo)
        {
            int frames = stereo.Length / 2;
            if (frames == 0) return 0;
            lock (_gate)
            {
                if (_tap == IntPtr.Zero) return 0;
                return StemCaptureNative.sc_tap_read(_tap, ref MemoryMarshal.GetReference(stereo), frames) * 2;
            }
        }

        public void SetProcesses(IReadOnlyList<uint> processes)
        {
            var ids = processes.ToArray();
            lock (_gate)
            {
                if (_tap == IntPtr.Zero) return;
                int rc = StemCaptureNative.sc_tap_set_processes(_tap, ids, ids.Length);
                if (rc != 0) throw new InvalidOperationException(CoreText.Format("Capture.Mac.ProcessesFailed", rc));
            }
        }

        public bool TryPollEvent(out MacTapEvent e)
        {
            e = default;
            lock (_gate)
            {
                if (_tap == IntPtr.Zero || StemCaptureNative.sc_tap_poll_event(_tap, out int code) == 0) return false;
                e = (MacTapEvent)code;
                return true;
            }
        }

        public MacTapStats Stats()
        {
            lock (_gate)
            {
                if (_tap == IntPtr.Zero || StemCaptureNative.sc_tap_stats(_tap, _stats) != 0) return default;
                return new MacTapStats(
                    BitConverter.ToUInt64(_stats, 0), BitConverter.ToUInt64(_stats, 8), BitConverter.ToUInt64(_stats, 16), BitConverter.ToUInt64(_stats, 24),
                    BitConverter.ToUInt64(_stats, 32), BitConverter.ToUInt64(_stats, 40), BitConverter.ToUInt64(_stats, 48),
                    BitConverter.ToSingle(_stats, 56), BitConverter.ToInt32(_stats, 60) != 0);
            }
        }

        public void Dispose()
        {
            IntPtr tap;
            lock (_gate)
            {
                tap = _tap;
                _tap = IntPtr.Zero;
            }
            // Outside the lock: the shim waits for a blocked sc_tap_start to come back, which needs no lock of ours.
            if (tap != IntPtr.Zero) StemCaptureNative.sc_tap_destroy(tap);
        }
    }
}
