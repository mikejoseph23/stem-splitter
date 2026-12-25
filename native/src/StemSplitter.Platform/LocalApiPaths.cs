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

    /// <summary>The places for the library <paramref name="paths"/> names, or null when no shared one is involved: then there is no API.</summary>
    /// <remarks>A library somebody chose with <c>STEM_LIBRARY_DIR</c> gets a pipe of its own, so a test never meets the real app.</remarks>
    public static LocalApiPaths? From(IAppPaths paths, AppPathsEnvironment env) => paths.SharedLibraryRoot is not { } library ? null : new(
        AppPaths.JoinFor(env.Os, library, ".api"),
        PipePrefix + env.UserId + (string.IsNullOrEmpty(env.GetEnvironmentVariable("STEM_LIBRARY_DIR")) ? "" : "-" + PathId(library)));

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
