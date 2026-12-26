using System.Diagnostics;
using System.Globalization;

namespace StemSplitter.Core.Platform;

/// <summary>What the copy an <see cref="IAppRelauncher"/> starts is told on its command line, and what it does first.</summary>
public static class AppRestart
{
    /// <summary>The window opens without coming to the front.</summary>
    public const string BehindSwitch = "--behind";

    /// <summary>The argument before the id of the process to wait for (Windows, where the new copy starts before the old one is gone).</summary>
    public const string AfterSwitch = "--after";

    /// <summary>How long the new copy waits. Quitting takes at most half a minute; a copy that hangs is left to the person.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(2);

    /// <summary>In the new copy, before anything else: waits for the process its arguments name. Returns at once when they name none.</summary>
    public static void WaitForPrevious(IReadOnlyList<string> args)
    {
        if (args.Count < 2 || args[0] != AfterSwitch || !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out int pid)) return;
        try
        {
            using var previous = Process.GetProcessById(pid);
            previous.WaitForExit(Patience);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { } // gone already
    }
}
