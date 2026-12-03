using StemSplitter.Core.Platform;

namespace StemSplitter.Platform;

/// <summary>
/// Finds user-installed tools. A GUI app does not inherit the shell's PATH, so the search order is: the
/// <c>STEM_&lt;TOOL&gt;</c> environment variable (<c>STEM_FFMPEG</c>), then the process PATH, then the usual install
/// folders (<c>/opt/homebrew/bin</c>, <c>/usr/local/bin</c>, <c>/usr/bin</c> and a few more on macOS and Linux; on Windows
/// the PATH saved in the registry and the winget, Scoop and Chocolatey folders, see <see cref="Windows.WindowsToolFolders"/>).
/// <c>ffprobe</c> is also looked for next to the file <c>STEM_FFMPEG</c> names. A tool that is missing says how to
/// install it, the same guidance as the Python version.
/// </summary>
public sealed class SystemToolLocator : IToolLocator
{
    private readonly PlatformKind _os;
    private readonly IReadOnlyList<string> _searchFolders;
    private readonly Func<string, string?> _getEnvironmentVariable;

    /// <summary>Searches the process environment, the process PATH and the usual folders for the current OS.</summary>
    public SystemToolLocator(PlatformKind os)
        : this(os, DefaultFolders(os, Environment.GetEnvironmentVariable("PATH")), Environment.GetEnvironmentVariable) { }

    /// <summary>Searches exactly these folders, in order, with no environment overrides (for tests).</summary>
    public SystemToolLocator(PlatformKind os, IReadOnlyList<string> searchFolders)
        : this(os, searchFolders, _ => null) { }

    /// <summary>Searches exactly these folders, in order, after the overrides <paramref name="getEnvironmentVariable"/> returns.</summary>
    public SystemToolLocator(PlatformKind os, IReadOnlyList<string> searchFolders, Func<string, string?> getEnvironmentVariable)
    {
        _os = os;
        _searchFolders = searchFolders;
        _getEnvironmentVariable = getEnvironmentVariable;
    }

    /// <inheritdoc />
    public ToolLocation FFmpeg => Locate("ffmpeg");

    /// <inheritdoc />
    public ToolLocation FFprobe => Locate("ffprobe");

    /// <inheritdoc />
    public ToolLocation Locate(string toolName)
    {
        if (toolName.Length == 0 || toolName.IndexOfAny(new[] { '/', '\\' }) >= 0 || toolName.Contains(".."))
            throw new ArgumentException("A tool name has no path separators.", nameof(toolName));

        var fileName = ExecutableName(toolName);

        // 1. An explicit override: STEM_FFMPEG=/path/to/ffmpeg. A wrong one is an error, not a silent fallback.
        var variable = "STEM_" + toolName.ToUpperInvariant().Replace('-', '_');
        var overridden = ExpandHome(_getEnvironmentVariable(variable));
        if (!string.IsNullOrWhiteSpace(overridden))
        {
            return File.Exists(overridden)
                ? new ToolLocation(toolName, overridden, Capability.Yes)
                : new ToolLocation(toolName, null, Capability.No($"{variable} is set to {overridden}, but there is no file there."));
        }

        // 2. ffprobe ships with ffmpeg, so it sits next to an overridden ffmpeg.
        if (toolName == "ffprobe" && ExpandHome(_getEnvironmentVariable("STEM_FFMPEG")) is { Length: > 0 } ffmpegPath
            && Path.GetDirectoryName(ffmpegPath) is { Length: > 0 } ffmpegFolder)
        {
            var sibling = Path.Combine(ffmpegFolder, fileName);
            if (File.Exists(sibling)) return new ToolLocation(toolName, sibling, Capability.Yes);
        }

        // 3. PATH, then the usual install folders.
        foreach (var folder in _searchFolders)
        {
            if (string.IsNullOrWhiteSpace(folder)) continue;
            var candidate = Path.Combine(folder, fileName);
            if (File.Exists(candidate)) return new ToolLocation(toolName, candidate, Capability.Yes);
        }
        return new ToolLocation(toolName, null, Capability.No(InstallHint(toolName)));
    }

    private string ExecutableName(string toolName) => _os == PlatformKind.Windows ? toolName + ".exe" : toolName;

    private static string? ExpandHome(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        path = path.Trim();
        if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[1..].TrimStart('/', '\\'));
        return path;
    }

    private string InstallHint(string tool)
    {
        var what = tool == "ffmpeg" ? "ffmpeg" : $"{tool} (it comes with ffmpeg)";
        var variable = "STEM_" + tool.ToUpperInvariant();
        return _os switch
        {
            PlatformKind.MacOS => $"{what} was not found. Install it with \"brew install ffmpeg\", or set {variable} to its path.",
            PlatformKind.Windows => $"{what} was not found. Install it with \"winget install --id Gyan.FFmpeg -e\", add its folder to PATH, or set {variable} to its path.",
            _ => $"{what} was not found. Install ffmpeg with your package manager, or set {variable} to its path.",
        };
    }

    private static IReadOnlyList<string> DefaultFolders(PlatformKind os, string? path)
    {
        var folders = new List<string>();
        if (!string.IsNullOrEmpty(path)) folders.AddRange(path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
        if (os == PlatformKind.MacOS) folders.AddRange(new[] { "/opt/homebrew/bin", "/usr/local/bin", "/usr/bin", "/opt/local/bin" });
        else if (os == PlatformKind.Linux) folders.AddRange(new[] { "/usr/local/bin", "/usr/bin", "/snap/bin" });
        else if (os == PlatformKind.Windows) folders.AddRange(Windows.WindowsToolFolders.ForCurrentUser());
        return folders;
    }
}
