using System.Security.Cryptography;
using System.Text;
using StemSplitter.Core.Library;
using StemSplitter.Core.Platform;

namespace StemSplitter.Platform;

/// <summary>
/// The per-OS folders from the native plan's Toolchain contract. <c>STEM_CACHE_DIR</c> overrides the library root with a
/// plain folder of songs, <c>STEM_LIBRARY_DIR</c> with a format 3 library (the Python version reads the same two), and
/// <c>STEM_DATA_DIR</c> overrides the data root; all are used as given (a leading <c>~</c> in the first two is the home
/// folder). <c>STEM_RECORDINGS_DIR</c> overrides where recordings go; without it, a set <c>STEM_DATA_DIR</c> puts them in
/// <c>&lt;data&gt;/recordings</c>, so an experiment that moves the data never writes into the real Music folder.
/// With only <c>STEM_DATA_DIR</c>, songs are in a plain folder there. Without any of the three, they are in the usual folder of versions up to 2.1.1, or in the shared library's usual folder
/// once the person shares them; that is decided when it is first asked for. Nothing else here touches the disk.
/// </summary>
/// <remarks>
/// Paths are joined with the separator of the OS they are for (<c>\</c> for Windows, <c>/</c> otherwise), not the one this
/// process runs on, so the result for a given environment is the same on every machine (tests ask for every OS).
/// </remarks>
public sealed class AppPaths : IAppPaths
{
    /// <summary>The control socket path may not exceed this many UTF-8 bytes (the Unix limit is about 104).</summary>
    public const int MaxSocketPathBytes = 100;

    /// <summary>The Windows control pipe's name starts with this; the rest names the user and the data root.</summary>
    public const string PipePrefix = "stem-splitter-ctl-";

    private const string AppDirName = "stem-splitter";
    private const string SharedDirName = "Shared Song Library";

    /// <summary>Hex digits of the data root's hash that name its fallback socket or its pipe.</summary>
    private const int FallbackIdLength = 12;

    private readonly Lazy<LibraryPlace> _library;

    /// <summary>Builds the paths for the given environment.</summary>
    /// <param name="env">The environment.</param>
    /// <param name="choose">
    /// Decides between the shared library's usual folder and the older one, given in this order. Never called when a variable
    /// names a folder. Null: the older one, without looking.
    /// </param>
    public AppPaths(AppPathsEnvironment env, Func<string, string, LibraryPlace>? choose = null)
    {
        var os = env.Os;
        string? Env(string name) => env.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : null;
        string Join(params string[] parts) => JoinFor(os, parts);

        string defaultLibrary, olderLibrary, defaultData, defaultRecordings;
        switch (os)
        {
            case PlatformKind.MacOS:
                defaultLibrary = Join(env.Home, "Music", SharedDirName);
                olderLibrary = Join(env.Home, "Library", "Caches", AppDirName);
                defaultData = Join(env.Home, "Library", "Application Support", AppDirName);
                defaultRecordings = Join(env.Home, "Music", "Stem Splitter");
                break;
            case PlatformKind.Windows:
                var local = Env("LOCALAPPDATA") ?? Join(Env("USERPROFILE") ?? env.Home, "AppData", "Local");
                defaultLibrary = Join(local, SharedDirName); // not the Music folder, which OneDrive may sync
                olderLibrary = Join(local, AppDirName, "cache");
                defaultData = Join(local, AppDirName, "data");
                defaultRecordings = Join(Env("USERPROFILE") ?? env.Home, "Music", "Stem Splitter");
                break;
            default:
                // XDG base directories: a value that is not an absolute path is invalid and ignored (the spec's rule).
                string? Xdg(string name) => Env(name) is { } v && v.StartsWith('/') ? v : null;
                string share = Xdg("XDG_DATA_HOME") ?? Join(env.Home, ".local", "share");
                defaultLibrary = Join(share, "shared-song-library");
                olderLibrary = Join(Xdg("XDG_CACHE_HOME") ?? Join(env.Home, ".cache"), AppDirName);
                defaultData = Join(share, AppDirName);
                defaultRecordings = Join(Xdg("XDG_MUSIC_DIR") ?? Join(env.Home, "Music"), "Stem Splitter");
                break;
        }

        // STEM_CACHE_DIR is what tests set to stay away from a real library, so it wins.
        string? InHome(string? path) => path is not null && (path == "~" || path.StartsWith("~/", StringComparison.Ordinal) || os == PlatformKind.Windows && path.StartsWith("~\\", StringComparison.Ordinal))
            ? Join(env.Home, path[1..].TrimStart('/', '\\')) : path;
        string? plain = InHome(Env("STEM_CACHE_DIR")), shared = InHome(Env("STEM_LIBRARY_DIR"));
        _library = plain is not null ? new(new LibraryPlace(plain, false))
            : shared is not null ? new(new LibraryPlace(shared, true))
            : Env("STEM_DATA_DIR") is { } data ? new(new LibraryPlace(Join(data, "library"), false)) // an experiment stays away from the real one
            : new(() => choose?.Invoke(defaultLibrary, olderLibrary) ?? new LibraryPlace(olderLibrary, false, Usual: defaultLibrary));
        DataRoot = Env("STEM_DATA_DIR") ?? defaultData;
        RecordingsRoot = Env("STEM_RECORDINGS_DIR") ?? (Env("STEM_DATA_DIR") is not null ? Join(DataRoot, "recordings") : defaultRecordings);
        ModelsRoot = Join(DataRoot, "models");
        LogsRoot = Join(DataRoot, "logs");
        SettingsFile = Join(DataRoot, "settings.json");
        ControlEndpoint = ControlEndpointFor(os, DataRoot, env.UserId);
    }

    /// <summary>The library folder of this run, and what is to be moved there.</summary>
    public LibraryPlace Library => _library.Value;

    /// <inheritdoc />
    public string LibraryRoot => Library.Root;

    /// <inheritdoc />
    public bool LibraryIsShared => Library.IsShared;

    /// <inheritdoc />
    public string? SharedLibraryRoot => Library.SharedRoot;

    /// <inheritdoc />
    public bool SharingIsOn => Library.Sharing || Library.IsShared;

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

    /// <summary>Joins path parts with <paramref name="os"/>'s separator, like <see cref="Path.Combine(string[])"/> on that OS.</summary>
    internal static string JoinFor(PlatformKind os, params string[] parts)
    {
        char sep = os == PlatformKind.Windows ? '\\' : '/';
        var s = new StringBuilder();
        foreach (var part in parts)
        {
            if (part.Length == 0) continue;
            if (s.Length > 0 && s[^1] != sep && !(os == PlatformKind.Windows && s[^1] == '/')) s.Append(sep);
            s.Append(part);
        }
        return s.ToString();
    }

    private static string ControlEndpointFor(PlatformKind os, string dataRoot, string userId)
    {
        // One endpoint per data root, never one per user: a shared one would let a command meant for one data root (a CLI
        // run with its own STEM_DATA_DIR) reach another copy's host and act in that copy's data (D9: a CLI's
        // `models install --accept` consented inside a running app's data root this way).
        if (os == PlatformKind.Windows)
        {
            // Pipe names are one namespace for the whole machine, so the user is part of the name too (the pipe itself
            // only lets its owner in). Windows paths ignore case and take either slash, so the root is normalized first.
            var root = OperatingSystem.IsWindows() ? Path.GetFullPath(dataRoot) : dataRoot;
            root = root.Replace('/', '\\').TrimEnd('\\').ToLowerInvariant();
            return PipePrefix + Id(userId + "\n" + root);
        }
        var inData = JoinFor(os, dataRoot, "ctl.sock");
        if (Encoding.UTF8.GetByteCount(inData) <= MaxSocketPathBytes) return inData;
        return Path.Combine(Path.GetTempPath(), $"stem-splitter-{userId}", $"ctl-{Id(Path.GetFullPath(dataRoot))}.sock");
    }

    private static string Id(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..FallbackIdLength];
}
