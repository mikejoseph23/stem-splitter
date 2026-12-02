using System.Reflection;
using StemSplitter.Core.Hardware;

namespace StemSplitter.Hosting;

/// <summary>
/// Settings baked in at build time as assembly metadata (see <c>native/Directory.Build.props</c>): the address the
/// benchmark window's "Email Results" goes to, and the app version.
/// </summary>
public static class BuildSettings
{
    /// <summary>The metadata key and MSBuild property of the benchmark report address.</summary>
    public const string BenchmarkReportEmailKey = "BenchmarkReportEmail";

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
