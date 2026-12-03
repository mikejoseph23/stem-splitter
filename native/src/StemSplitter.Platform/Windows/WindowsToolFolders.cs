using Microsoft.Win32;

namespace StemSplitter.Platform.Windows;

/// <summary>
/// Where ffmpeg lives on Windows when the process's PATH does not say. An app started from the Start menu gets Explorer's
/// environment, which is the PATH of when the user signed in: ffmpeg installed after that (with winget, say) is not on it.
/// So the search reads the user's and the machine's PATH as saved in the registry now, then the folders the usual installers
/// use: winget's links and packages, Scoop, Chocolatey, and a plain unzip into Program Files or C:\ffmpeg.
/// </summary>
public static class WindowsToolFolders
{
    /// <summary>The folders to search after the process PATH, in order, for this machine and user.</summary>
    public static IReadOnlyList<string> ForCurrentUser()
    {
        var saved = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            saved.AddRange(Split(ReadPath(Registry.CurrentUser, "Environment")));
            saved.AddRange(Split(ReadPath(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment")));
        }
        return Usual(saved, Environment.GetEnvironmentVariable, SubFolders);
    }

    /// <summary>
    /// The search list from the saved PATH entries and the environment, with <paramref name="subFolders"/> listing a folder's
    /// subfolders (or nothing when it does not exist). Duplicates are dropped, the first one wins.
    /// </summary>
    public static IReadOnlyList<string> Usual(IEnumerable<string> savedPath, Func<string, string?> env, Func<string, IEnumerable<string>> subFolders)
    {
        string? Env(string name) => env(name) is { Length: > 0 } v ? v : null;
        var list = new List<string>(savedPath);
        var local = Env("LOCALAPPDATA") ?? (Env("USERPROFILE") is { } home ? Path.Combine(home, "AppData", "Local") : null);
        if (local is not null)
        {
            var winget = Path.Combine(local, "Microsoft", "WinGet");
            list.Add(Path.Combine(winget, "Links"));
            // winget unpacks portable packages such as Gyan.FFmpeg under Packages\<id>_<source>\<version folder>\bin.
            foreach (var package in subFolders(Path.Combine(winget, "Packages"))
                         .Where(p => Path.GetFileName(p).Contains("FFmpeg", StringComparison.OrdinalIgnoreCase))
                         .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                foreach (var version in subFolders(package).OrderByDescending(p => p, StringComparer.OrdinalIgnoreCase))
                    list.Add(Path.Combine(version, "bin"));
            }
        }
        if (Env("USERPROFILE") is { } profile) list.Add(Path.Combine(profile, "scoop", "shims"));
        if (Env("ProgramData") is { } data) list.Add(Path.Combine(data, "chocolatey", "bin"));
        if (Env("ProgramFiles") is { } programs) list.Add(Path.Combine(programs, "ffmpeg", "bin"));
        if (Env("SystemDrive") is { } drive) list.Add(Path.Combine(drive + Path.DirectorySeparatorChar, "ffmpeg", "bin"));
        return list.Where(f => f.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static IEnumerable<string> Split(string? path) =>
        string.IsNullOrEmpty(path) ? [] : path.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static IEnumerable<string> SubFolders(string folder)
    {
        try { return Directory.Exists(folder) ? Directory.GetDirectories(folder) : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static string? ReadPath(RegistryKey hive, string subKey)
    {
        try
        {
            using var key = hive.OpenSubKey(subKey);
            // REG_EXPAND_SZ entries such as %USERPROFILE%\bin come back expanded.
            return key?.GetValue("Path") as string;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}
