using System.Reflection;
using StemSplitter.Core.Hardware;

namespace StemSplitter.Hosting;

/// <summary>
/// Settings baked in at build time as assembly metadata (see <c>native/Directory.Build.props</c>): the address the
/// benchmark window's "Email Results" goes to, the app version, and whether this is a build for other people.
/// </summary>
public static class BuildSettings
{
    /// <summary>The metadata key and MSBuild property of the benchmark report address.</summary>
    public const string BenchmarkReportEmailKey = "BenchmarkReportEmail";

    /// <summary>The metadata key and MSBuild property that mark a release. Only the three packaging scripts set it.</summary>
    public const string ReleaseBuildKey = "StemReleaseBuild";

    /// <summary>The environment variable that lets any other build turn sharing on and move the older songs: <c>1</c>.</summary>
    public const string MoveLibraryVariable = "STEM_MOVE_LIBRARY";

    /// <summary>
    /// Whether this build may turn sharing on and move the older songs. Neither happens before the person says so. A release
    /// may. A build from source must be told to, because the older library on a developer's computer is a real one.
    /// </summary>
    public static bool MayMoveSongs(Func<string, string?> env) => IsRelease(typeof(BuildSettings).Assembly) || env(MoveLibraryVariable) == "1";

    /// <summary>True when <paramref name="assembly"/> was built by a packaging script.</summary>
    public static bool IsRelease(Assembly assembly) =>
        assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Any(a => a.Key == ReleaseBuildKey && a.Value == "true");

    /// <summary>The share options this build was made with.</summary>
    public static BenchmarkShareOptions BenchmarkShare() => BenchmarkShare(typeof(BuildSettings).Assembly);

    /// <summary>The share options baked into <paramref name="assembly"/>.</summary>
    public static BenchmarkShareOptions BenchmarkShare(Assembly assembly)
    {
        string? email = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == BenchmarkReportEmailKey)?.Value;
        return new BenchmarkShareOptions(string.IsNullOrWhiteSpace(email) ? null : email.Trim(), AppVersion(assembly));
    }

    /// <summary>"0.3.0": the assembly's informational version without any "+commit" suffix.</summary>
    public static string AppVersion(Assembly assembly)
    {
        string? info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            int plus = info.IndexOf('+', StringComparison.Ordinal);
            return plus > 0 ? info[..plus] : info;
        }
        var v = assembly.GetName().Version;
        return v is null ? "0.0.0" : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
    }
}
