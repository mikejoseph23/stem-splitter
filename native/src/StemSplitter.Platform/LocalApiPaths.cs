using System.Security.Cryptography;
using System.Text;
using StemSplitter.Core.Platform;

namespace StemSplitter.Platform;

/// <summary>Where the local API is found (<c>docs/local-api.md</c>, "Transport"). Nothing here touches the disk.</summary>
/// <param name="EndpointFolder">Mac: the folder of <c>endpoint.json</c>, <c>.api</c> in the shared library.</param>
/// <param name="PipeName">Windows: the pipe's name, without <c>\\.\pipe\</c>.</param>
public sealed record LocalApiPaths(string EndpointFolder, string PipeName)
{
    /// <summary>The pipe name before the account's identifier.</summary>
    public const string PipePrefix = "stem-splitter-api-";

    /// <summary>The places for an environment, or null when <c>STEM_CACHE_DIR</c> is set: a plain folder of songs has no API.</summary>
    public static LocalApiPaths? From(AppPathsEnvironment env)
    {
        string? Env(string name) => env.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : null;
        string Join(params string[] parts) => AppPaths.JoinFor(env.Os, parts);
        if (Env("STEM_CACHE_DIR") is not null) return null;

        string? chosen = Env("STEM_LIBRARY_DIR");
        if (chosen is not null && (chosen == "~" || chosen.StartsWith("~/", StringComparison.Ordinal) || (env.Os == PlatformKind.Windows && chosen.StartsWith("~\\", StringComparison.Ordinal))))
            chosen = chosen.Length <= 2 ? env.Home : Join(env.Home, chosen[2..]);
        string library = chosen ?? env.Os switch
        {
            PlatformKind.MacOS => Join(env.Home, "Music", "Shared Song Library"),
            PlatformKind.Windows => Join(Env("LOCALAPPDATA") ?? Join(Env("USERPROFILE") ?? env.Home, "AppData", "Local"), "Shared Song Library"),
            _ => Join(Env("XDG_DATA_HOME") is { } x && x.StartsWith('/') ? x : Join(env.Home, ".local", "share"), "shared-song-library"),
        };

        string pipe = PipePrefix + env.UserId;
        if (chosen is not null) pipe += "-" + PathId(chosen);
        return new LocalApiPaths(Join(library, ".api"), pipe);
    }

    /// <summary>
    /// 12 hex digits for a library folder: the full path with backslashes, without one at the end, in lower case (invariant),
    /// as UTF-8, SHA-256.
    /// </summary>
    internal static string PathId(string folder)
    {
        string full = OperatingSystem.IsWindows() ? Path.GetFullPath(folder) : folder;
        full = full.Replace('/', '\\').TrimEnd('\\').ToLowerInvariant();
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(full)))[..12];
    }
}
