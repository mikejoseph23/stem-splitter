using System.Runtime.InteropServices;
using StemSplitter.Core.Platform;

namespace StemSplitter.Platform;

/// <summary>
/// Everything <see cref="AppPaths"/> reads from the outside world, gathered in one value so tests can supply it.
/// </summary>
/// <param name="Os">Which OS's rules to apply.</param>
/// <param name="Home">The user's home folder.</param>
/// <param name="GetEnvironmentVariable">Reads an environment variable; null or empty means unset.</param>
/// <param name="UserId">A stable per-user token for the short-socket fallback (the uid on Unix).</param>
public sealed record AppPathsEnvironment(
    PlatformKind Os,
    string Home,
    Func<string, string?> GetEnvironmentVariable,
    string UserId)
{
    /// <summary>The real process environment.</summary>
    public static AppPathsEnvironment FromCurrentProcess()
    {
        var os = OperatingSystem.IsWindows() ? PlatformKind.Windows
            : OperatingSystem.IsMacOS() ? PlatformKind.MacOS
            : PlatformKind.Linux;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new AppPathsEnvironment(os, home, Environment.GetEnvironmentVariable, CurrentUserId(os));
    }

    private static string CurrentUserId(PlatformKind os) =>
        os == PlatformKind.Windows ? Environment.UserName : GetUid().ToString();

    [DllImport("libc", EntryPoint = "getuid")]
    private static extern uint GetUid();
}
