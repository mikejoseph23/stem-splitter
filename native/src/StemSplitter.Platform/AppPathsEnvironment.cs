using System.Runtime.InteropServices;
using System.Security.Principal;
using StemSplitter.Core.Platform;

namespace StemSplitter.Platform;

/// <summary>
/// Everything <see cref="AppPaths"/> reads from the outside world, gathered in one value so tests can supply it.
/// </summary>
/// <param name="Os">Which OS's rules to apply.</param>
/// <param name="Home">The user's home folder.</param>
/// <param name="GetEnvironmentVariable">Reads an environment variable; null or empty means unset.</param>
/// <param name="UserId">A stable per-user token for the short-socket fallback and the pipe name (the uid on Unix, the SID on Windows).</param>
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
        Func<string, string?> env = Environment.GetEnvironmentVariable;
        if (os == PlatformKind.Linux)
        {
            // The Music folder is rarely in the environment; the desktop keeps its (possibly translated) name in
            // ~/.config/user-dirs.dirs. Read once, here, so AppPaths itself never touches the disk.
            var music = new Lazy<string?>(() => Linux.XdgUserDirs.Read(XdgMusicDir, home, Environment.GetEnvironmentVariable));
            env = name => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v
                : name == XdgMusicDir ? music.Value
                : null;
        }
        return new AppPathsEnvironment(os, home, env, CurrentUserId(os));
    }

    private const string XdgMusicDir = "XDG_MUSIC_DIR";

    private static string CurrentUserId(PlatformKind os)
    {
        if (os != PlatformKind.Windows) return GetUid().ToString(System.Globalization.CultureInfo.InvariantCulture);
        // The account's SID: two accounts may share a name (a local one and a domain one), never a SID.
        return OperatingSystem.IsWindows() ? WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName : Environment.UserName;
    }

    [DllImport("libc", EntryPoint = "getuid")]
    private static extern uint GetUid();
}
