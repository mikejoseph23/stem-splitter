using System.Security.Cryptography;
using System.Text;
using StemSplitter.Core.Platform;

namespace StemSplitter.Platform;

/// <summary>
/// The per-OS folders from the native plan's Toolchain contract. <c>STEM_CACHE_DIR</c> overrides the library root
/// (the Python version reads the same variable) and <c>STEM_DATA_DIR</c> overrides the data root; both are used as
/// given. Nothing here touches the disk.
/// </summary>
public sealed class AppPaths : IAppPaths
{
    /// <summary>The control socket path may not exceed this many UTF-8 bytes (the Unix limit is about 104).</summary>
    public const int MaxSocketPathBytes = 100;

    private const string AppDirName = "stem-splitter";

    /// <summary>Hex digits of the data root's hash that name its fallback socket.</summary>
    private const int FallbackIdLength = 12;

    /// <summary>Builds the paths for the given environment.</summary>
    public AppPaths(AppPathsEnvironment env)
    {
        var os = env.Os;
        string? Env(string name) => env.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : null;

        string defaultLibrary, defaultData, defaultRecordings;
        switch (os)
        {
            case PlatformKind.MacOS:
                defaultLibrary = Path.Combine(env.Home, "Library", "Caches", AppDirName);
                defaultData = Path.Combine(env.Home, "Library", "Application Support", AppDirName);
                defaultRecordings = Path.Combine(env.Home, "Music", "Stem Splitter");
                break;
            case PlatformKind.Windows:
                var local = Env("LOCALAPPDATA") ?? Path.Combine(env.Home, "AppData", "Local");
                defaultLibrary = Path.Combine(local, AppDirName, "cache");
                defaultData = Path.Combine(local, AppDirName, "data");
                defaultRecordings = Path.Combine(Env("USERPROFILE") ?? env.Home, "Music", "Stem Splitter");
                break;
            default:
                defaultLibrary = Path.Combine(Env("XDG_CACHE_HOME") ?? Path.Combine(env.Home, ".cache"), AppDirName);
                defaultData = Path.Combine(Env("XDG_DATA_HOME") ?? Path.Combine(env.Home, ".local", "share"), AppDirName);
                defaultRecordings = Path.Combine(Env("XDG_MUSIC_DIR") ?? Path.Combine(env.Home, "Music"), "Stem Splitter");
                break;
        }

        LibraryRoot = Env("STEM_CACHE_DIR") ?? defaultLibrary;
        DataRoot = Env("STEM_DATA_DIR") ?? defaultData;
        RecordingsRoot = defaultRecordings;
        ModelsRoot = Path.Combine(DataRoot, "models");
        LogsRoot = Path.Combine(DataRoot, "logs");
        SettingsFile = Path.Combine(DataRoot, "settings.json");
        ControlEndpoint = ControlEndpointFor(os, DataRoot, env.UserId);
    }

    /// <inheritdoc />
    public string LibraryRoot { get; }

    /// <inheritdoc />
    public string DataRoot { get; }

    /// <inheritdoc />
    public string ModelsRoot { get; }

    /// <inheritdoc />
    public string LogsRoot { get; }

    /// <inheritdoc />
    public string SettingsFile { get; }

    /// <inheritdoc />
    public string ControlEndpoint { get; }

    /// <inheritdoc />
    public string RecordingsRoot { get; }

    private static string ControlEndpointFor(PlatformKind os, string dataRoot, string userId)
    {
        if (os == PlatformKind.Windows) return "stem-splitter-ctl";
        var inData = Path.Combine(dataRoot, "ctl.sock");
        if (Encoding.UTF8.GetByteCount(inData) <= MaxSocketPathBytes) return inData;
        // One socket per data root, never one per user: a shared fallback would let a command meant for one data root
        // (a CLI run with its own STEM_DATA_DIR) reach another copy's host and act in that copy's data (D9: a CLI's
        // `models install --accept` consented inside a running app's data root this way).
        var id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(dataRoot))))[..FallbackIdLength];
        return Path.Combine(Path.GetTempPath(), $"stem-splitter-{userId}", $"ctl-{id}.sock");
    }
}
