// Sparkle spike app. Launched by ../run.sh with `open -n "<bundle>" --args <scenario>`:
//
//   standard   Sparkle's standard UI: a user-initiated check, then the spike clicks "Install Update" and
//              "Install and Relaunch" in Sparkle's own windows (ssu_debug_click), as a person would.
//   auto       No UI: automatic download, then the immediate-install block, then relaunch.
//   (none)     What a relaunched copy runs: log the version and the microphone permission, then quit.
//
// Everything goes to the log file named by the SpikeLog key in Info.plist (a relaunched app gets no environment).

using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace SparkleSpike;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        Log.Scenario = args.FirstOrDefault(a => !a.StartsWith("-psn", StringComparison.Ordinal)) ?? "";
        return AppBuilder.Configure<SpikeApp>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }
}

internal sealed class SpikeApp : Application
{
    private IClassicDesktopStyleApplicationLifetime? _desktop;

    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        _desktop = (IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!;
        var version = Native.BundleString("CFBundleShortVersionString") ?? "?";
        _desktop.MainWindow = new Window
        {
            Title = $"Sparkle Spike {version}",
            Width = 360,
            Height = 120,
            Content = new TextBlock { Text = $"Version {version}, scenario '{Log.Scenario}'", Margin = new Thickness(16) },
        };
        _desktop.ShutdownRequested += (_, e) => Log.Write($"ShutdownRequested (cancel={e.Cancel})");
        _desktop.Exit += (_, _) => Log.Write("Exit");
        Log.Write($"started version={version} pid={Environment.ProcessId} mic={Native.ssu_debug_mic_status()} " +
                  $"abi={Native.ssu_abi_version()} path={AppContext.BaseDirectory}");
        base.OnFrameworkInitializationCompleted();
        Dispatcher.UIThread.Post(Run, DispatcherPriority.Background);
    }

    private async void Run()
    {
        try
        {
            await RunScenario();
        }
        catch (Exception ex)
        {
            Log.Write("scenario failed: " + ex);
        }
    }

    private async Task RunScenario()
    {
        switch (Log.Scenario)
        {
            case "standard":
                Start(flags: 0);
                Log.Write($"canCheck={Native.ssu_can_check()}");
                Native.ssu_check_for_updates();
                await DriveWindows(["Install Update", "Install and Relaunch"]);
                break;
            case "auto":
                Start(flags: 1);
                Native.ssu_check_in_background();
                await DriveWindows([]);
                break;
            default:
                await Task.Delay(3000);
                Log.Write("quitting (no scenario)");
                _desktop!.Shutdown();
                break;
        }
    }

    private static unsafe void Start(int flags)
    {
        var err = new byte[512];
        var rc = Native.ssu_start(null, flags, &Native.OnEvent, err, err.Length);
        Log.Write(rc == 0 ? "sparkle started" : $"ssu_start failed rc={rc}: {Native.Text(err)}");
    }

    /// Clicks each button title in order as it appears, logging the windows whenever they change. Gives up after 120 s.
    private async Task DriveWindows(string[] clicks)
    {
        var next = 0;
        var last = "";
        var buf = new byte[4096];
        for (var i = 0; i < 240; i++)
        {
            await Task.Delay(500);
            Native.ssu_debug_windows(buf, buf.Length);
            var windows = Native.Text(buf);
            if (windows != last) { Log.Write("windows:\n" + windows); last = windows; }
            if (next < clicks.Length && Native.ssu_debug_click(clicks[next]) == 0)
            {
                Log.Write($"clicked '{clicks[next]}'");
                next++;
            }
        }
        Log.Write("gave up after 120 s; quitting");
        _desktop!.Shutdown();
    }
}

internal static partial class Native
{
    private const string Lib = "libstemupdater.dylib";

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    public static void OnEvent(int kind, IntPtr text) =>
        Log.Write($"event {kind} {(text == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(text))}");

    [LibraryImport(Lib)] public static partial int ssu_abi_version();
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static unsafe partial int ssu_start(string? feedUrl, int flags, delegate* unmanaged[Cdecl]<int, IntPtr, void> callback,
                                               byte[] err, int errLen);
    [LibraryImport(Lib)] public static partial int ssu_check_for_updates();
    [LibraryImport(Lib)] public static partial int ssu_check_in_background();
    [LibraryImport(Lib)] public static partial int ssu_can_check();
    [LibraryImport(Lib)] public static partial void ssu_debug_windows(byte[] buf, int len);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] public static partial int ssu_debug_click(string title);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int ssu_debug_bundle_string(string key, byte[] buf, int len);
    [LibraryImport(Lib)] public static partial int ssu_debug_mic_status();

    public static string? BundleString(string key)
    {
        var buf = new byte[1024];
        return ssu_debug_bundle_string(key, buf, buf.Length) == 0 ? Text(buf) : null;
    }

    public static string Text(byte[] buf)
    {
        var n = Array.IndexOf(buf, (byte)0);
        return Encoding.UTF8.GetString(buf, 0, n < 0 ? buf.Length : n);
    }
}

internal static class Log
{
    private static readonly object Gate = new();
    public static string Scenario { get; set; } = "";
    private static string? _path;

    public static void Write(string line)
    {
        _path ??= Native.BundleString("SpikeLog") ?? Path.Combine(Path.GetTempPath(), "sparkle-spike.log");
        lock (Gate)
            File.AppendAllText(_path, $"{DateTimeOffset.UtcNow:HH:mm:ss.fff} [{Environment.ProcessId}] {line}\n");
    }
}
