using System.Runtime.InteropServices;
using System.Text;
using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Mac.Updates;

/// <summary>The calls <see cref="MacSparkleUpdates"/> makes into <c>libstemupdater</c>, so tests can stand in a fake.</summary>
internal interface ISparkleShim
{
    /// <summary>Loads the library and checks its ABI. Never throws.</summary>
    Capability Probe();

    /// <summary><c>ssu_start</c> with the feed from Info.plist. 0 when queued; otherwise non-zero and <paramref name="error"/> says why.</summary>
    int Start(StemUpdaterNative.StartFlags flags, Action<StemUpdaterNative.EventKind, string?> onEvent, out string error);

    /// <summary><c>ssu_check_for_updates</c>: Sparkle's windows take it from here. 0 when queued.</summary>
    int CheckForUpdates();

    /// <summary><c>ssu_probe</c>: a check with no UI; answers through the events. 0 when queued.</summary>
    int ProbeForUpdate();

    bool CanCheck { get; }
    bool AutomaticChecks { get; set; }
    bool AutomaticDownloads { get; }
}

/// <summary>The real shim: <see cref="StemUpdaterNative"/>.</summary>
internal sealed class SparkleShim : ISparkleShim
{
    // The shim keeps the callback pointer for the life of the process, so the delegate must never be collected. The
    // updater starts once per process, so one static slot is enough (Platform allows this; Core and Hosting do not).
    private static StemUpdaterNative.EventCallback? s_callback;

    public Capability Probe() => StemUpdaterNative.Probe();

    public int Start(StemUpdaterNative.StartFlags flags, Action<StemUpdaterNative.EventKind, string?> onEvent, out string error)
    {
        var callback = new StemUpdaterNative.EventCallback((kind, text) =>
            onEvent((StemUpdaterNative.EventKind)kind, text == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(text)));
        s_callback = callback;
        var err = new byte[512];
        int rc = StemUpdaterNative.ssu_start(null, (int)flags, callback, err, err.Length);
        int len = Array.IndexOf(err, (byte)0);
        error = rc == 0 ? string.Empty : Encoding.UTF8.GetString(err, 0, len < 0 ? err.Length : len);
        return rc;
    }

    public int CheckForUpdates() => StemUpdaterNative.ssu_check_for_updates();

    public int ProbeForUpdate() => StemUpdaterNative.ssu_probe();

    public bool CanCheck => StemUpdaterNative.ssu_can_check() != 0;

    public bool AutomaticChecks
    {
        get => StemUpdaterNative.ssu_get_automatic_checks() != 0;
        set => StemUpdaterNative.ssu_set_automatic_checks(value ? 1 : 0);
    }

    public bool AutomaticDownloads => StemUpdaterNative.ssu_get_automatic_downloads() != 0;
}
