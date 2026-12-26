using System.Diagnostics;
using System.Globalization;
using StemSplitter.Core.Localization;
using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Windows;

/// <summary>
/// Starts the app again after it quits: the new copy is started at once, with this one's environment, and waits for this
/// process to end before it does anything else (<see cref="AppRestart.WaitForPrevious"/>).
/// </summary>
/// <remarks>Nothing here needs Windows, so its tests run everywhere.</remarks>
public sealed class WindowsAppRelauncher : IAppRelauncher
{
    private readonly string? _program;

    /// <summary>The running program.</summary>
    public WindowsAppRelauncher() : this(Environment.ProcessPath) { }

    /// <summary>The program at <paramref name="processPath"/> (tests).</summary>
    public WindowsAppRelauncher(string? processPath) =>
        _program = Path.GetFileNameWithoutExtension(processPath) is { Length: > 0 } name && !name.Equals("dotnet", StringComparison.OrdinalIgnoreCase) ? processPath : null;

    /// <inheritdoc />
    public Capability Supported => _program is null ? Capability.No(CoreText.Get("Relaunch.NotAProgram")) : Capability.Yes;

    /// <inheritdoc />
    public void RelaunchAfterExit(IReadOnlyDictionary<string, string?> changes, bool behind = false)
    {
        if (_program is null) throw new NotSupportedException(Supported.Reason);
        Process.Start(StartInfo(_program, Environment.ProcessId, changes, behind))?.Dispose();
    }

    /// <summary>What is started, and how.</summary>
    internal static ProcessStartInfo StartInfo(string program, int pid, IReadOnlyDictionary<string, string?> changes, bool behind)
    {
        var info = new ProcessStartInfo(program) { UseShellExecute = false };
        info.ArgumentList.Add(AppRestart.AfterSwitch);
        info.ArgumentList.Add(pid.ToString(CultureInfo.InvariantCulture));
        if (behind) info.ArgumentList.Add(AppRestart.BehindSwitch);
        foreach (var (name, value) in changes)
        {
            if (value is null) info.Environment.Remove(name);
            else info.Environment[name] = value;
        }
        return info;
    }
}
