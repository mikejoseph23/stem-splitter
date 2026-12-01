using StemSplitter.Core.Platform;

namespace StemSplitter.Platform;

/// <summary>
/// Finds user-installed tools on the PATH and in the usual install folders. A GUI app does not inherit the shell's
/// PATH, so Homebrew and similar folders are searched explicitly.
/// </summary>
public sealed class SystemToolLocator : IToolLocator
{
    private readonly PlatformKind _os;
    private readonly IReadOnlyList<string> _searchFolders;

    /// <summary>Searches the process PATH plus the usual folders for the current OS.</summary>
    public SystemToolLocator(PlatformKind os) : this(os, DefaultFolders(os, Environment.GetEnvironmentVariable("PATH"))) { }

    /// <summary>Searches exactly these folders, in order (for tests).</summary>
    public SystemToolLocator(PlatformKind os, IReadOnlyList<string> searchFolders)
    {
        _os = os;
        _searchFolders = searchFolders;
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

        var fileName = _os == PlatformKind.Windows ? toolName + ".exe" : toolName;
        foreach (var folder in _searchFolders)
        {
            if (string.IsNullOrWhiteSpace(folder)) continue;
            var candidate = Path.Combine(folder, fileName);
            if (File.Exists(candidate)) return new ToolLocation(toolName, candidate, Capability.Yes);
        }
        return new ToolLocation(toolName, null, Capability.No(InstallHint(toolName)));
    }

    private string InstallHint(string tool) => _os switch
    {
        PlatformKind.MacOS => $"{tool} was not found; install it with \"brew install ffmpeg\".",
        PlatformKind.Windows => $"{tool} was not found; install ffmpeg and add it to PATH.",
        _ => $"{tool} was not found; install ffmpeg with your package manager.",
    };

    private static IReadOnlyList<string> DefaultFolders(PlatformKind os, string? path)
    {
        var folders = new List<string>();
        if (!string.IsNullOrEmpty(path)) folders.AddRange(path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
        if (os == PlatformKind.MacOS) folders.AddRange(new[] { "/opt/homebrew/bin", "/usr/local/bin", "/opt/local/bin" });
        else if (os == PlatformKind.Linux) folders.AddRange(new[] { "/usr/local/bin", "/usr/bin", "/snap/bin" });
        return folders;
    }
}
