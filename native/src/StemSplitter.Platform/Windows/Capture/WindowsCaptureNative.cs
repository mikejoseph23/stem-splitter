using System.Runtime.InteropServices;
using System.Text;
using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Windows.Capture;

/// <summary>One audio session on an active output device, as the shim lists it.</summary>
/// <param name="Pid">The process that owns it (0 when several processes share it, like the system sounds).</param>
/// <param name="Active">True while it has a stream running (the app is playing, though maybe silence).</param>
/// <param name="SystemSounds">True for the Windows system sounds session.</param>
/// <param name="Peak">Its current peak meter, 0 to 1 (negative when unreadable).</param>
internal readonly record struct WinSession(uint Pid, bool Active, bool SystemSounds, float Peak);

/// <summary>Counters from the capture thread. All times are one monotonic clock in nanoseconds.</summary>
internal readonly record struct WinLoopbackStats(
    long Callbacks,
    long Frames,
    long OverrunFrames,
    long NowNs,
    long LastCallbackNs,
    long LastNonzeroNs,
    long SilentPackets,
    float Peak,
    bool Running);

/// <summary>What happened to a capture that its owner has to act on.</summary>
[Flags]
internal enum WinLoopbackEvents
{
    None = 0,

    /// <summary>The capture thread stopped on its own (the device was invalidated, or an error).</summary>
    Stopped = 1,

    /// <summary>Windows reported a gap in the audio.</summary>
    Discontinuity = 2,
}

/// <summary>One process loopback client and its ring. Disposing closes it.</summary>
internal interface IWinLoopback : IDisposable
{
    /// <summary>Starts the capture thread and the client.</summary>
    /// <exception cref="InvalidOperationException">Windows refused.</exception>
    void Start();

    /// <summary>Stops the client and the thread; what the ring holds stays readable.</summary>
    void Stop();

    /// <summary>Reads interleaved stereo floats at 44.1 kHz from the ring; returns the floats read. Non-blocking.</summary>
    int Read(Span<float> stereo);

    /// <summary>Applies <paramref name="gain"/> to every sample from now on and writes silence for the next <paramref name="settle"/>.</summary>
    void SetGain(float gain, TimeSpan settle);

    /// <summary>The capture thread's counters.</summary>
    WinLoopbackStats Stats();

    /// <summary>Returns and clears what happened since the last call.</summary>
    WinLoopbackEvents PollEvents();
}

/// <summary>
/// What the Windows capture provider needs from the shim and the OS. The real one is <see cref="WindowsCaptureNative"/>;
/// tests give the provider a fake, so grouping apps, following an app that restarts, turning the source down and silence
/// run without a sound card.
/// </summary>
internal interface IWindowsCaptureNative
{
    /// <summary>Whether process loopback works here (Windows 10 version 2004 or later, the shim present).</summary>
    Capability Availability { get; }

    /// <summary>The audio sessions on every active output device.</summary>
    IReadOnlyList<WinSession> ListSessions();

    /// <summary>The processes running now.</summary>
    IReadOnlyList<WinProcess> ListProcesses();

    /// <summary>The full path of a process's executable, or null when it cannot be read.</summary>
    string? ExePath(uint pid);

    /// <summary>What the user calls the program at <paramref name="exePath"/>.</summary>
    string DisplayName(string exePath);

    /// <summary>Opens (does not start) a process loopback of <paramref name="pid"/>'s tree, or of everything but it when <paramref name="exclude"/>.</summary>
    /// <exception cref="InvalidOperationException">Windows refused; the message says why.</exception>
    IWinLoopback Open(uint pid, bool exclude);

    /// <summary>The volume (0 to 1) of the process's audio sessions, or null when it has none.</summary>
    float? AppVolume(uint pid);

    /// <summary>Sets the volume of every audio session of the process; returns how many changed.</summary>
    int SetAppVolume(uint pid, float level);
}

/// <summary>
/// The P/Invoke surface of <c>stemcapturewin.dll</c> (<c>native/shim/stemcapture-win/stemcapturewin.c</c>) and the process
/// list. The function set, the constants and the two record layouts are an ABI contract: bump <c>SCW_ABI_VERSION</c> in the
/// C file and <see cref="AbiVersion"/> here together.
/// </summary>
internal sealed class WindowsCaptureNative : IWindowsCaptureNative
{
    internal const string Lib = "stemcapturewin";
    internal const int AbiVersion = 1;

    /// <summary>Windows 10 version 2004 (build 19041) brought process loopback.</summary>
    internal const int FirstBuildWithProcessLoopback = 19041;

    private const int RingSeconds = 8;
    private readonly Lazy<Capability> _availability = new(Probe);

    /// <inheritdoc />
    public Capability Availability => _availability.Value;

    private static Capability Probe()
    {
        if (!OperatingSystem.IsWindows()) return Capability.No("Capturing app and system audio this way works only on Windows.");
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, FirstBuildWithProcessLoopback))
            return Capability.No("Capturing app or system audio needs Windows 10 version 2004 or later; this computer runs an older Windows.");
        try
        {
            int abi = scw_abi_version();
            if (abi != AbiVersion)
                return Capability.No($"The capture library is version {abi}, but this build of Stem Splitter needs version {AbiVersion}. Install Stem Splitter again.");
            if (scw_stats_size() != Marshal.SizeOf<ScwStats>() || scw_session_size() != Marshal.SizeOf<ScwSession>())
                return Capability.No("The capture library does not match this build of Stem Splitter. Install Stem Splitter again.");
            return Capability.Yes;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return Capability.No("The capture library (stemcapturewin.dll) is missing from this copy of Stem Splitter. Install it again.");
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<WinSession> ListSessions()
    {
        RequireAvailable();
        var buffer = new ScwSession[256];
        int n = scw_list_sessions(buffer, buffer.Length);
        if (n < 0) throw new InvalidOperationException($"Windows did not list the audio sessions (error {n}).");
        var list = new List<WinSession>(n);
        for (int i = 0; i < n; i++)
            list.Add(new WinSession(buffer[i].Pid, buffer[i].State == 1, buffer[i].SystemSounds != 0, buffer[i].Peak));
        return list;
    }

    /// <inheritdoc />
    public IReadOnlyList<WinProcess> ListProcesses() => WindowsProcessTable.Snapshot();

    /// <inheritdoc />
    public string? ExePath(uint pid) => WindowsProcessTable.ExePath(pid);

    /// <inheritdoc />
    public string DisplayName(string exePath) => WindowsProcessTable.DisplayName(exePath);

    /// <inheritdoc />
    public IWinLoopback Open(uint pid, bool exclude)
    {
        RequireAvailable();
        var error = new byte[512];
        var handle = scw_open(pid, exclude ? 1 : 0, RingSeconds, error, error.Length);
        if (handle == IntPtr.Zero) throw new InvalidOperationException(Text(error));
        return new Loopback(handle);
    }

    /// <inheritdoc />
    public float? AppVolume(uint pid)
    {
        RequireAvailable();
        int n = scw_app_volume(pid, -1f, out float previous);
        return n >= 0 && previous >= 0 ? previous : null;
    }

    /// <inheritdoc />
    public int SetAppVolume(uint pid, float level)
    {
        RequireAvailable();
        int n = scw_app_volume(pid, Math.Clamp(level, 0f, 1f), out _);
        if (n < 0) throw new InvalidOperationException($"Windows did not change the app's volume (error {n}).");
        return n;
    }

    private void RequireAvailable()
    {
        if (!Availability.Supported) throw new NotSupportedException(Availability.Reason);
    }

    private static string Text(byte[] buffer)
    {
        int end = Array.IndexOf(buffer, (byte)0);
        var text = Encoding.UTF8.GetString(buffer, 0, end < 0 ? buffer.Length : end);
        return text.Length > 0 ? text : "Windows refused the capture.";
    }

    private sealed class Loopback : IWinLoopback
    {
        private IntPtr _handle;
        private readonly object _gate = new();

        public Loopback(IntPtr handle) => _handle = handle;

        public void Start()
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_handle == IntPtr.Zero, this);
                if (scw_start(_handle) != 0) throw new InvalidOperationException("Windows would not start the capture.");
            }
        }

        public void Stop()
        {
            lock (_gate)
            {
                if (_handle != IntPtr.Zero) scw_stop(_handle);
            }
        }

        public int Read(Span<float> stereo)
        {
            int frames = stereo.Length / 2;
            if (frames == 0) return 0;
            lock (_gate)
            {
                if (_handle == IntPtr.Zero) return 0;
                return scw_read(_handle, ref MemoryMarshal.GetReference(stereo), frames) * 2;
            }
        }

        public void SetGain(float gain, TimeSpan settle)
        {
            lock (_gate)
            {
                if (_handle != IntPtr.Zero) scw_set_gain(_handle, gain, (int)Math.Clamp(settle.TotalMilliseconds, 0, 60_000));
            }
        }

        public WinLoopbackStats Stats()
        {
            lock (_gate)
            {
                if (_handle == IntPtr.Zero) return default;
                scw_get_stats(_handle, out var s);
                return new WinLoopbackStats(s.Callbacks, s.Frames, s.OverrunFrames, s.NowNs, s.LastCallbackNs, s.LastNonzeroNs,
                    s.SilentPackets, s.Peak, s.Running != 0);
            }
        }

        public WinLoopbackEvents PollEvents()
        {
            lock (_gate)
            {
                return _handle == IntPtr.Zero ? WinLoopbackEvents.None : (WinLoopbackEvents)scw_poll_events(_handle);
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_handle == IntPtr.Zero) return;
                scw_close(_handle);
                _handle = IntPtr.Zero;
            }
        }
    }

    // ------------------------------------------------------------------------------------------ the ABI

    /// <summary><c>scw_stats</c>: seven int64, a float and an int32 (64 bytes).</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct ScwStats
    {
        public long Callbacks;
        public long Frames;
        public long OverrunFrames;
        public long NowNs;
        public long LastCallbackNs;
        public long LastNonzeroNs;
        public long SilentPackets;
        public float Peak;
        public int Running;
    }

    /// <summary><c>scw_session</c>: uint32 pid, int32 state, int32 system_sounds, float peak (16 bytes).</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct ScwSession
    {
        public uint Pid;
        public int State;
        public int SystemSounds;
        public float Peak;
    }

    [DllImport(Lib, EntryPoint = "scw_abi_version")] private static extern int scw_abi_version();
    [DllImport(Lib, EntryPoint = "scw_stats_size")] private static extern int scw_stats_size();
    [DllImport(Lib, EntryPoint = "scw_session_size")] private static extern int scw_session_size();
    [DllImport(Lib, EntryPoint = "scw_open")] private static extern IntPtr scw_open(uint pid, int exclude, int ringSeconds, [Out] byte[] error, int errorCapacity);
    [DllImport(Lib, EntryPoint = "scw_start")] private static extern int scw_start(IntPtr capture);
    [DllImport(Lib, EntryPoint = "scw_stop")] private static extern int scw_stop(IntPtr capture);
    [DllImport(Lib, EntryPoint = "scw_close")] private static extern void scw_close(IntPtr capture);
    [DllImport(Lib, EntryPoint = "scw_read")] private static extern int scw_read(IntPtr capture, ref float output, int maxFrames);
    [DllImport(Lib, EntryPoint = "scw_set_gain")] private static extern int scw_set_gain(IntPtr capture, float gain, int settleMs);
    [DllImport(Lib, EntryPoint = "scw_get_stats")] private static extern int scw_get_stats(IntPtr capture, out ScwStats stats);
    [DllImport(Lib, EntryPoint = "scw_poll_events")] private static extern int scw_poll_events(IntPtr capture);
    [DllImport(Lib, EntryPoint = "scw_list_sessions")] private static extern int scw_list_sessions([Out] ScwSession[] sessions, int capacity);
    [DllImport(Lib, EntryPoint = "scw_app_volume")] private static extern int scw_app_volume(uint pid, float set, out float previous);
}
