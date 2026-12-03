using System.Runtime.InteropServices;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Localization;

namespace StemSplitter.Platform.Mac.Updates;

/// <summary>
/// The raw P/Invoke surface of <c>libstemupdater</c> (<c>native/shim/stemupdater-mac/StemUpdater.swift</c>, Sparkle 2
/// over a C ABI). The library is built separately from this assembly, so the function set, the event numbers and the
/// start flags are an ABI contract: bump <c>abiVersion</c> in the Swift file and <see cref="AbiVersion"/> here together.
/// </summary>
/// <remarks>
/// Every function may be called from any thread: the shim hops to the main queue itself, getters answer from a mirror
/// without waiting, and events arrive on the main thread. <c>ssu_start</c> needs NSApplication to be running (after
/// Avalonia's framework initialization). The library links <c>Sparkle.framework</c> through the rpath
/// <c>@executable_path/../Frameworks</c>, so it loads inside the app bundle and nowhere else unless Sparkle is already
/// loaded (the test host loads it first).
/// </remarks>
internal static class StemUpdaterNative
{
    internal const string Lib = "stemupdater";
    internal const int AbiVersion = 1;

    /// <summary>The callback's event kinds (<c>Event</c> in the Swift file). The text is UTF-8, may be null, and is valid only during the call.</summary>
    internal enum EventKind
    {
        FoundUpdate = 1,     // text: display version
        NoUpdate = 2,        // text: reason, if any
        Aborted = 3,         // text: error; also "Sparkle could not start: ..."
        WillInstall = 4,     // text: display version
        WillRelaunch = 5,
        FinishedCycle = 6,   // text: error, if any
        Downloaded = 7,      // text: display version
    }

    /// <summary><c>ssu_start</c> flags.</summary>
    [Flags]
    internal enum StartFlags
    {
        None = 0,
        /// <summary>Automated update tests only: download silently and install at once, then relaunch.</summary>
        InstallImmediately = 1,
    }

    /// <summary>The event callback. Keep the delegate alive for the life of the process: the shim holds it after <c>ssu_start</c>.</summary>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void EventCallback(int kind, IntPtr text);

    [DllImport(Lib, EntryPoint = "ssu_abi_version")] internal static extern int ssu_abi_version();

    /// <summary>Queues the start on the main queue; 0 when queued, else non-zero with a sentence in <paramref name="err"/>.</summary>
    [DllImport(Lib, EntryPoint = "ssu_start")]
    internal static extern int ssu_start([MarshalAs(UnmanagedType.LPUTF8Str)] string? feedUrl, int flags, EventCallback? callback, byte[] err, int errLen);

    [DllImport(Lib, EntryPoint = "ssu_check_for_updates")] internal static extern int ssu_check_for_updates();
    [DllImport(Lib, EntryPoint = "ssu_check_in_background")] internal static extern int ssu_check_in_background();
    [DllImport(Lib, EntryPoint = "ssu_probe")] internal static extern int ssu_probe();
    [DllImport(Lib, EntryPoint = "ssu_can_check")] internal static extern int ssu_can_check();
    [DllImport(Lib, EntryPoint = "ssu_set_automatic_checks")] internal static extern void ssu_set_automatic_checks(int on);
    [DllImport(Lib, EntryPoint = "ssu_get_automatic_checks")] internal static extern int ssu_get_automatic_checks();
    [DllImport(Lib, EntryPoint = "ssu_set_automatic_downloads")] internal static extern void ssu_set_automatic_downloads(int on);
    [DllImport(Lib, EntryPoint = "ssu_get_automatic_downloads")] internal static extern int ssu_get_automatic_downloads();

    internal static string NotMacReason => CoreText.Get("Updates.SparkleNeedsMac");
    internal const string NotBuiltReason = "The updater library is not built or Sparkle is missing. Run native/shim/stemupdater-mac/build.sh.";

    /// <summary>The reason given when the library on disk is an older or newer build than this assembly expects.</summary>
    internal const string StaleReason = "The updater library is out of date. Run native/shim/stemupdater-mac/build.sh.";

    /// <summary>Loads the library and checks its ABI version. Never throws.</summary>
    internal static Capability Probe() => Probe(ssu_abi_version);

    /// <summary>As <see cref="Probe()"/>, through <paramref name="abiProbe"/> (tests pass one that throws or lies).</summary>
    internal static Capability Probe(Func<int> abiProbe)
    {
        if (!OperatingSystem.IsMacOS()) return Capability.No(NotMacReason);
        try
        {
            return abiProbe() == AbiVersion ? Capability.Yes : Capability.No(StaleReason);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return Capability.No(NotBuiltReason);
        }
    }
}
