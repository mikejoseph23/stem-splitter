namespace StemSplitter.Core.Platform;

/// <summary>Where an external tool was found, or why it was not.</summary>
/// <param name="Name">The tool name without an extension, such as <c>ffmpeg</c>.</param>
/// <param name="Path">Full path when found, otherwise null.</param>
/// <param name="Availability">Supported when found; otherwise a sentence saying how to install it.</param>
public sealed record ToolLocation(string Name, string? Path, Capability Availability);

/// <summary>
/// Finds user-installed tools. A GUI app does not inherit the shell's PATH, so implementations also search the
/// usual install folders. <c>ffmpeg</c> is only ever a user-installed program run as a separate process.
/// </summary>
public interface IToolLocator
{
    /// <summary>Looks for a tool by name (no extension, no path separators).</summary>
    ToolLocation Locate(string toolName);

    /// <summary><c>ffmpeg</c>, used to decode input files.</summary>
    ToolLocation FFmpeg { get; }

    /// <summary><c>ffprobe</c>, used to read tags and durations.</summary>
    ToolLocation FFprobe { get; }
}
