using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

[assembly: InternalsVisibleTo("StemSplitter.Platform.Tests")]

namespace StemSplitter.Platform.Audio;

/// <summary>
/// The raw P/Invoke surface of <c>libstemaudio</c> (<c>native/shim/stemaudio/stemaudio.c</c>). Only
/// <see cref="MiniAudioEngine"/> calls it. The library is built separately from this assembly, so the function set,
/// the constants and the two record layouts are an ABI contract: bump <c>SA_ABI_VERSION</c> in the C file and
/// <see cref="AbiVersion"/> here together. The engine refuses a library whose version or record sizes differ.
/// </summary>
/// <remarks>
/// Classic <c>DllImport</c> with blittable arguments (spans go in as <c>ref float</c>), so the project needs no
/// <c>AllowUnsafeBlocks</c>. The library is copied next to this assembly by the Platform project, where the default
/// probing finds <c>libstemaudio.dylib</c> (macOS) or <c>stemaudio.dll</c> (Windows) without a resolver.
/// </remarks>
internal static class StemAudioNative
{
    internal const string Lib = "stemaudio";
    internal const int AbiVersion = 5;

    internal const int Ok = 0;
    internal const int ErrorLost = -8;
    internal const int ErrorDecode = -9;

    internal const int StateClosed = 0;
    internal const int StateStopped = 1;
    internal const int StateRunning = 2;
    internal const int StateLost = 3;

    internal const int KindOutput = 0;
    internal const int KindInput = 1;

    internal const int TapRecord = 0;
    internal const int TapInput = 1;

    internal const int NotifyStopped = 1;
    internal const int NotifyRerouted = 2;
    internal const int NotifyDeviceDied = 3;

    internal const int MaxStems = 16;

    /// <summary><c>sa_device_rec</c>: <c>char id[256]; char name[256]; int32 is_default; int32 reserved;</c></summary>
    internal const int DeviceIdMax = 256;
    internal const int DeviceNameMax = 256;
    internal const int DeviceRecordSize = DeviceIdMax + DeviceNameMax + 8;
    internal const int DeviceIsDefaultOffset = DeviceIdMax + DeviceNameMax;

    [DllImport(Lib, EntryPoint = "sa_abi_version")] internal static extern int sa_abi_version();
    [DllImport(Lib, EntryPoint = "sa_stats_size")] internal static extern int sa_stats_size();
    [DllImport(Lib, EntryPoint = "sa_device_rec_size")] internal static extern int sa_device_rec_size();
    [DllImport(Lib, EntryPoint = "sa_ramp_frames")] internal static extern int sa_ramp_frames();

    [DllImport(Lib, EntryPoint = "sa_create")] internal static extern StemAudioHandle sa_create();
    [DllImport(Lib, EntryPoint = "sa_destroy")] internal static extern void sa_destroy(IntPtr engine);
    [DllImport(Lib, EntryPoint = "sa_last_error")] internal static extern IntPtr sa_last_error(StemAudioHandle e);
    [DllImport(Lib, EntryPoint = "sa_configure")] internal static extern int sa_configure(StemAudioHandle e, int stems, int ringFrames);
    [DllImport(Lib, EntryPoint = "sa_backend_name")] internal static extern IntPtr sa_backend_name(StemAudioHandle e);
    [DllImport(Lib, EntryPoint = "sa_devices")] internal static extern int sa_devices(StemAudioHandle e, int kind, [Out] byte[] records, int capacity);

    [DllImport(Lib, EntryPoint = "sa_open")]
    internal static extern int sa_open(StemAudioHandle e,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? outputId,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? inputId);

    [DllImport(Lib, EntryPoint = "sa_start")] internal static extern int sa_start(StemAudioHandle e);
    [DllImport(Lib, EntryPoint = "sa_stop")] internal static extern int sa_stop(StemAudioHandle e);
    [DllImport(Lib, EntryPoint = "sa_close")] internal static extern void sa_close(StemAudioHandle e);
    [DllImport(Lib, EntryPoint = "sa_state")] internal static extern int sa_state(StemAudioHandle e);

    [DllImport(Lib, EntryPoint = "sa_write")] internal static extern int sa_write(StemAudioHandle e, ref float frames, int count, uint generation);
    [DllImport(Lib, EntryPoint = "sa_flush")] internal static extern void sa_flush(StemAudioHandle e, uint generation);
    [DllImport(Lib, EntryPoint = "sa_queued_frames")] internal static extern int sa_queued_frames(StemAudioHandle e);

    [DllImport(Lib, EntryPoint = "sa_set_stem_gain")] internal static extern void sa_set_stem_gain(StemAudioHandle e, int stem, float linear);
    [DllImport(Lib, EntryPoint = "sa_set_master_gain")] internal static extern void sa_set_master_gain(StemAudioHandle e, float linear);
    [DllImport(Lib, EntryPoint = "sa_set_speed")] internal static extern int sa_set_speed(StemAudioHandle e, float speed);
    [DllImport(Lib, EntryPoint = "sa_set_transpose")] internal static extern int sa_set_transpose(StemAudioHandle e, float semitones);
    [DllImport(Lib, EntryPoint = "sa_has_stretch")] internal static extern int sa_has_stretch(StemAudioHandle e);
    [DllImport(Lib, EntryPoint = "sa_set_unstretched_stem")] internal static extern int sa_set_unstretched_stem(StemAudioHandle e, int stem);
    [DllImport(Lib, EntryPoint = "sa_set_monitor")] internal static extern void sa_set_monitor(StemAudioHandle e, int on, float linear);

    [DllImport(Lib, EntryPoint = "sa_read_levels")]
    internal static extern void sa_read_levels(StemAudioHandle e, ref float stemPeaks, int count, out float monitorPeak, out float masterPeak);

    [DllImport(Lib, EntryPoint = "sa_get_clock")]
    internal static extern void sa_get_clock(StemAudioHandle e, out long frames, out uint generation, out long underruns, out double latency, out double held, out double speed);

    /// <summary>The clock without the latency (pass zero): atomics only, where asking for the latency may call into the device.</summary>
    [DllImport(Lib, EntryPoint = "sa_get_clock")]
    internal static extern void sa_get_clock(StemAudioHandle e, out long frames, out uint generation, out long underruns, IntPtr latency, out double held, out double speed);

    [DllImport(Lib, EntryPoint = "sa_enable_tap")] internal static extern void sa_enable_tap(StemAudioHandle e, int which, int on);
    [DllImport(Lib, EntryPoint = "sa_read_record")] internal static extern int sa_read_record(StemAudioHandle e, ref float output, int maxFrames);
    [DllImport(Lib, EntryPoint = "sa_read_input")] internal static extern int sa_read_input(StemAudioHandle e, ref float output, int maxFrames);
    [DllImport(Lib, EntryPoint = "sa_get_stats")] internal static extern int sa_get_stats(StemAudioHandle e, out StemAudioStats stats);

    [DllImport(Lib, EntryPoint = "sa_test_render")] internal static extern int sa_test_render(StemAudioHandle e, ref float output, int frames, ref float duplexIn);
    [DllImport(Lib, EntryPoint = "sa_test_render")] internal static extern int sa_test_render(StemAudioHandle e, ref float output, int frames, IntPtr duplexIn);
    [DllImport(Lib, EntryPoint = "sa_test_push_input")] internal static extern int sa_test_push_input(StemAudioHandle e, ref float input, int frames);
    [DllImport(Lib, EntryPoint = "sa_test_notify")] internal static extern void sa_test_notify(StemAudioHandle e, int type, int wantRunning, int isInput);
    [DllImport(Lib, EntryPoint = "sa_test_lost")] internal static extern int sa_test_lost(StemAudioHandle e);
    [DllImport(Lib, EntryPoint = "sa_test_resample")]
    internal static extern int sa_test_resample(int rateIn, int rateOut, float[] input, int inputFrames, [Out] float[] output, int outputCapacity, int block);

    // File decoding (sa_decode_*): independent of any engine handle. Open, Read and Close run on one thread.
    [DllImport(Lib, EntryPoint = "sa_decode_available")] internal static extern int sa_decode_available();

    [DllImport(Lib, EntryPoint = "sa_decode_open")]
    internal static extern int sa_decode_open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out int rate, out int channels, out long frames,
        out IntPtr decoder, [Out] byte[] error, int errorCapacity);

    [DllImport(Lib, EntryPoint = "sa_decode_read")]
    internal static extern int sa_decode_read(IntPtr decoder, ref float frames, int maxFrames, [Out] byte[] error, int errorCapacity);

    [DllImport(Lib, EntryPoint = "sa_decode_close")] internal static extern void sa_decode_close(IntPtr decoder);

    [DllImport(Lib, EntryPoint = "sa_decode_tags")]
    internal static extern int sa_decode_tags([MarshalAs(UnmanagedType.LPUTF8Str)] string path, [Out] byte[] title, int titleCapacity, [Out] byte[] artist, int artistCapacity);

    // File encoding (sa_encode_*): AAC in an .m4a file with the OS encoder (macOS, Windows). Open, Write and Finish run on one thread.
    [DllImport(Lib, EntryPoint = "sa_encode_available")] internal static extern int sa_encode_available();

    [DllImport(Lib, EntryPoint = "sa_encode_m4a_open")]
    internal static extern int sa_encode_m4a_open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int rate, int channels, int bitrate,
        out IntPtr encoder, [Out] byte[] error, int errorCapacity);

    [DllImport(Lib, EntryPoint = "sa_encode_write")]
    internal static extern int sa_encode_write(IntPtr encoder, ref float frames, int count, [Out] byte[] error, int errorCapacity);

    [DllImport(Lib, EntryPoint = "sa_encode_finish")] internal static extern int sa_encode_finish(IntPtr encoder, [Out] byte[] error, int errorCapacity);
    [DllImport(Lib, EntryPoint = "sa_encode_discard")] internal static extern void sa_encode_discard(IntPtr encoder);

    internal static string Utf8(IntPtr p) => p == IntPtr.Zero ? string.Empty : Marshal.PtrToStringUTF8(p) ?? string.Empty;
}

/// <summary>Owns one <c>sa_engine</c>; <c>sa_destroy</c> closes the devices and frees it.</summary>
internal sealed class StemAudioHandle : SafeHandle
{
    public StemAudioHandle() : base(IntPtr.Zero, ownsHandle: true) { }

    public override bool IsInvalid => handle == IntPtr.Zero;

    protected override bool ReleaseHandle()
    {
        StemAudioNative.sa_destroy(handle);
        return true;
    }
}

/// <summary>Mirror of <c>sa_stats</c>: 8 doubles then 15 int64s, so the layout is the same on every target.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct StemAudioStats
{
    public double DeviceRateOut;
    public double DeviceRateIn;
    public double PeriodFramesOut;
    public double PeriodFramesIn;
    public double OutputLatencySeconds;
    public double DriftPpm;
    public double MonitorFillSeconds;
    public double MonitorTargetSeconds;
    public long Callbacks;
    public long CallbackFramesMin;
    public long CallbackFramesMax;
    public long Underruns;
    public long UnderrunFrames;
    public long MonitorUnderruns;
    public long MonitorOverruns;
    public long MonitorResyncs;
    public long RecordOverruns;
    public long InputOverruns;
    public long Reroutes;
    public long State;
    public long Duplex;
    public long Stems;
    public long InputLost;
}
