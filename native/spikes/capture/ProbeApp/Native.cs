using System.Runtime.InteropServices;

namespace StemCaptureProbe;

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ScpProc
{
    public uint ObjectId;
    public int Pid, Running, RunningInput, RunningOutput, Reserved;
    public fixed byte BundleId[256];

    public string Bundle
    {
        get
        {
            fixed (byte* p = BundleId) return Marshal.PtrToStringUTF8((IntPtr)p) ?? "";
        }
    }
}

[StructLayout(LayoutKind.Sequential)]
internal struct ScpTiming
{
    public ulong FirstFrame;
    public uint Frames, Flags;
    public ulong InputHostNs, NowHostNs;
    public double InputSampleTime;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ScpStats
{
    public ulong Callbacks, ZeroCallbacks, FramesTotal, OverrunFrames;
    public uint CbMin, CbMax, CbLast;
    public float Peak;
    public uint EvFormat, EvAlive, EvDefaultOut, EvProcList, EvRate, EvStreams, EvOverload, EvTapDesc;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ScpClick
{
    public ulong Index, RenderNowNs, RenderTsNs;
    public uint Offset, BufferFrames;
}

internal static unsafe class Scp
{
    private const string Lib = "stemcaptureprobe";
    public const int Abi = 4;

    [DllImport(Lib)] public static extern int scp_abi();
    [DllImport(Lib)] public static extern ulong scp_now_ns();
    [DllImport(Lib)] public static extern int scp_poll_event(byte* buf, int len);
    [DllImport(Lib)] public static extern uint scp_pid_to_process(int pid);
    [DllImport(Lib)] public static extern int scp_proc_size();
    [DllImport(Lib)] public static extern int scp_list_processes(ScpProc* outp, int cap);
    [DllImport(Lib)] public static extern int scp_default_output(byte* uid, int uidLen, byte* name, int nameLen, out double rate);
    [DllImport(Lib)] public static extern int scp_tcc_preflight([MarshalAs(UnmanagedType.LPUTF8Str)] string service);

    [DllImport(Lib)]
    public static extern IntPtr scp_tap_create(int global, int* pids, int npids, [MarshalAs(UnmanagedType.LPUTF8Str)] string? bundleIds,
        int mute, int mono, int restore, int privateTap, int subdevice, int ringFrames, byte* err, int errLen);

    [DllImport(Lib)] public static extern int scp_tap_set_pids(IntPtr t, int* pids, int npids);
    [DllImport(Lib)] public static extern int scp_tap_format(IntPtr t, out double rate, out int channels, out int bits, out uint flags);
    [DllImport(Lib)] public static extern int scp_tap_start(IntPtr t, byte* err, int errLen);
    [DllImport(Lib)] public static extern int scp_tap_stop(IntPtr t);
    [DllImport(Lib)] public static extern void scp_tap_destroy(IntPtr t);
    [DllImport(Lib)] public static extern int scp_tap_read(IntPtr t, float* outp, int maxFrames);
    [DllImport(Lib)] public static extern int scp_timing_size();
    [DllImport(Lib)] public static extern int scp_tap_read_timing(IntPtr t, ScpTiming* outp, int max);
    [DllImport(Lib)] public static extern int scp_stats_size();
    [DllImport(Lib)] public static extern int scp_tap_stats(IntPtr t, out ScpStats s);

    [DllImport(Lib)] public static extern int scp_out_start(int mode, double freq, float amp, double periodS, byte* err, int errLen);
    [DllImport(Lib)] public static extern int scp_out_read_clicks(ScpClick* outp, int max);
    [DllImport(Lib)] public static extern int scp_click_size();
    [DllImport(Lib)] public static extern void scp_out_stop();

    public static void CheckAbi()
    {
        if (scp_abi() != Abi) throw new InvalidOperationException($"libstemcaptureprobe ABI {scp_abi()}, expected {Abi}");
        if (scp_proc_size() != sizeof(ScpProc) || scp_timing_size() != sizeof(ScpTiming) || scp_stats_size() != sizeof(ScpStats)
            || scp_click_size() != sizeof(ScpClick))
            throw new InvalidOperationException("record sizes differ between the library and the program");
    }

    public static IEnumerable<string> DrainEvents()
    {
        var buf = stackalloc byte[1024];
        var list = new List<string>();
        while (scp_poll_event(buf, 1024) == 1) list.Add(Marshal.PtrToStringUTF8((IntPtr)buf) ?? "");
        return list;
    }
}

/// <summary>The subset of libstemaudio's flat ABI the input-device check needs (see Platform/Audio/StemAudioNative.cs).</summary>
internal static unsafe class Sa
{
    private const string Lib = "stemaudio";
    public const int KindInput = 1;
    public const int TapInput = 1;

    [DllImport(Lib)] public static extern int sa_abi_version();
    [DllImport(Lib)] public static extern IntPtr sa_create();
    [DllImport(Lib)] public static extern void sa_destroy(IntPtr e);
    [DllImport(Lib)] public static extern IntPtr sa_last_error(IntPtr e);
    [DllImport(Lib)] public static extern int sa_configure(IntPtr e, int stems, int ringFrames);
    [DllImport(Lib)] public static extern int sa_devices(IntPtr e, int kind, byte* records, int capacity);
    [DllImport(Lib)] public static extern int sa_device_rec_size();
    [DllImport(Lib)]
    public static extern int sa_open(IntPtr e, [MarshalAs(UnmanagedType.LPUTF8Str)] string? outId, [MarshalAs(UnmanagedType.LPUTF8Str)] string? inId);
    [DllImport(Lib)] public static extern int sa_start(IntPtr e);
    [DllImport(Lib)] public static extern int sa_stop(IntPtr e);
    [DllImport(Lib)] public static extern void sa_close(IntPtr e);
    [DllImport(Lib)] public static extern void sa_enable_tap(IntPtr e, int which, int on);
    [DllImport(Lib)] public static extern int sa_read_input(IntPtr e, float* output, int maxFrames);

    public static string LastError(IntPtr e) => Marshal.PtrToStringUTF8(sa_last_error(e)) ?? "";
}
