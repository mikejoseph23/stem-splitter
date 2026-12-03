using System.Diagnostics;
using System.Text;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Updates;
using StemSplitter.Core.Localization;

namespace StemSplitter.Platform.Windows.Updates;

/// <summary>
/// Installs a downloaded MSI after the app has exited: a hidden Windows PowerShell waits for this process, then runs
/// <c>msiexec /i &lt;msi&gt; /passive /norestart</c> with a verbose log. The MSI is per-user (no elevation, no prompt beyond
/// its progress bar) and its major upgrade replaces the installed version; the user's library and settings live
/// elsewhere and are not touched. The app is not relaunched, like Sparkle's install on quit.
/// </summary>
public sealed class MsiInstallerLauncher : IInstallerLauncher
{
    /// <summary>The sentence on every OS but Windows.</summary>
    public static string NotWindowsReason => CoreText.Get("Updates.MsiNeedsWindows");

    /// <inheritdoc />
    public Capability Availability => OperatingSystem.IsWindows() ? Capability.Yes : Capability.No(NotWindowsReason);

    /// <inheritdoc />
    public string Extension => ".msi";

    /// <inheritdoc />
    public void InstallAfterExit(string installerPath, string logPath)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException(NotWindowsReason);
        string system = Environment.SystemDirectory;
        var start = new ProcessStartInfo(Path.Combine(system, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        foreach (string arg in Arguments(Environment.ProcessId, installerPath, logPath, Path.Combine(system, "msiexec.exe")))
            start.ArgumentList.Add(arg);
        using var helper = Process.Start(start) ?? throw new InvalidOperationException(CoreText.Get("Updates.InstallerNotStarted"));
    }

    /// <summary>The helper's arguments: the script travels base64-encoded, so no path needs shell quoting.</summary>
    public static IReadOnlyList<string> Arguments(int processId, string installerPath, string logPath, string msiexec) =>
        ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden",
         "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(Script(processId, installerPath, logPath, msiexec)))];

    /// <summary>
    /// The helper script: wait (at most two minutes) for the app to exit, then install. msiexec's own command line quotes
    /// each path; PowerShell's single-quoted strings need only their quotes doubled.
    /// </summary>
    public static string Script(int processId, string installerPath, string logPath, string msiexec)
    {
        static string Ps(string s) => "'" + s.Replace("'", "''", StringComparison.Ordinal) + "'";
        string args = $"/i \"{installerPath}\" /passive /norestart /l*v \"{logPath}\"";
        return string.Join('\n',
            "$ErrorActionPreference = 'SilentlyContinue'",
            $"Wait-Process -Id {processId} -Timeout 120",
            $"Start-Process -FilePath {Ps(msiexec)} -ArgumentList {Ps(args)} -Wait");
    }
}
