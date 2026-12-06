using System.Runtime.InteropServices;
using System.Text;

namespace StemSplitter.Platform.Mac.Capture;

/// <summary>
/// The raw P/Invoke surface of <c>libstemcapture</c> (<c>native/shim/stemcapture-mac/StemCapture.m</c>). Only
/// <see cref="MacCaptureNative"/> calls it. The library is built separately from this assembly, so the function set and the
/// two record layouts are an ABI contract: bump <c>SC_ABI</c> in the C file and <see cref="AbiVersion"/> here together.
/// </summary>
internal static class StemCaptureNative
{
    internal const string Lib = "stemcapture";
    internal const int AbiVersion = 3;

    /// <summary><c>sc_proc</c>: six int32s and two reserved, then three 256-byte strings.</summary>
    internal const int ProcRecordSize = 32 + 3 * 256;
    internal const int ProcBundleOffset = 32;
    internal const int ProcAppIdOffset = 32 + 256;
    internal const int ProcAppNameOffset = 32 + 512;
    internal const int StringMax = 256;

    /// <summary><c>sc_stats</c>: seven uint64, a float and two int32, padded to a multiple of 8.</summary>
    internal const int StatsSize = 72;

    [DllImport(Lib, EntryPoint = "sc_abi_version")] internal static extern int sc_abi_version();
    [DllImport(Lib, EntryPoint = "sc_proc_size")] internal static extern int sc_proc_size();
    [DllImport(Lib, EntryPoint = "sc_stats_size")] internal static extern int sc_stats_size();
    [DllImport(Lib, EntryPoint = "sc_now_ns")] internal static extern ulong sc_now_ns();

    [DllImport(Lib, EntryPoint = "sc_list_processes")] internal static extern int sc_list_processes([Out] byte[] records, int capacity);
    [DllImport(Lib, EntryPoint = "sc_list_apps")] internal static extern int sc_list_apps([Out] byte[] records, int capacity);
    [DllImport(Lib, EntryPoint = "sc_app_icon")]
    internal static extern int sc_app_icon([MarshalAs(UnmanagedType.LPUTF8Str)] string appId, int size, [Out] byte[] bgra, int capacity);
    [DllImport(Lib, EntryPoint = "sc_default_output_rate")] internal static extern double sc_default_output_rate();
    [DllImport(Lib, EntryPoint = "sc_watch_create")] internal static extern IntPtr sc_watch_create();
    [DllImport(Lib, EntryPoint = "sc_watch_pids")] internal static extern int sc_watch_pids(IntPtr watch, int[] pids, int count);
    [DllImport(Lib, EntryPoint = "sc_watch_poll")] internal static extern int sc_watch_poll(IntPtr watch);
    [DllImport(Lib, EntryPoint = "sc_watch_destroy")] internal static extern void sc_watch_destroy(IntPtr watch);
    [DllImport(Lib, EntryPoint = "sc_self_process")] internal static extern uint sc_self_process();
    [DllImport(Lib, EntryPoint = "sc_default_output_name")] internal static extern int sc_default_output_name([Out] byte[] name, int length);

    [DllImport(Lib, EntryPoint = "sc_tcc_system_audio")] internal static extern int sc_tcc_system_audio();
    [DllImport(Lib, EntryPoint = "sc_mic_status")] internal static extern int sc_mic_status();
    [DllImport(Lib, EntryPoint = "sc_mic_request")] internal static extern int sc_mic_request(int timeoutMs);

    [DllImport(Lib, EntryPoint = "sc_tap_create")]
    internal static extern IntPtr sc_tap_create(int global, uint[] processes, int count, int mute, int ringFrames, [Out] byte[] error, int errorLength);

    [DllImport(Lib, EntryPoint = "sc_tap_set_processes")] internal static extern int sc_tap_set_processes(IntPtr tap, uint[] processes, int count);
    [DllImport(Lib, EntryPoint = "sc_tap_format")] internal static extern int sc_tap_format(IntPtr tap, out double rate, out int channels);
    [DllImport(Lib, EntryPoint = "sc_tap_start")] internal static extern int sc_tap_start(IntPtr tap, [Out] byte[] error, int errorLength);
    [DllImport(Lib, EntryPoint = "sc_tap_stop")] internal static extern int sc_tap_stop(IntPtr tap);
    [DllImport(Lib, EntryPoint = "sc_tap_destroy")] internal static extern void sc_tap_destroy(IntPtr tap);
    [DllImport(Lib, EntryPoint = "sc_tap_read")] internal static extern int sc_tap_read(IntPtr tap, ref float output, int maxFrames);
    [DllImport(Lib, EntryPoint = "sc_tap_poll_event")] internal static extern int sc_tap_poll_event(IntPtr tap, out int code);
    [DllImport(Lib, EntryPoint = "sc_tap_stats")] internal static extern int sc_tap_stats(IntPtr tap, [Out] byte[] stats);

    /// <summary>Test hook: which buffer of an <c>AudioBufferList</c> holds the tap, and its samples. No Core Audio, no permission.</summary>
    [DllImport(Lib, EntryPoint = "sc_extract_tap")] internal static extern uint sc_extract_tap(IntPtr bufferList, int channels, [Out] float[] output, uint maxFrames);

    [DllImport(Lib, EntryPoint = "sc_reap")] internal static extern int sc_reap(int deadOnly);
    [DllImport(Lib, EntryPoint = "sc_count_public_taps")] internal static extern int sc_count_public_taps();

    internal static string Utf8(byte[] buffer, int offset = 0, int max = -1)
    {
        int end = offset;
        int limit = max < 0 ? buffer.Length : Math.Min(buffer.Length, offset + max);
        while (end < limit && buffer[end] != 0) end++;
        return Encoding.UTF8.GetString(buffer, offset, end - offset);
    }
}
