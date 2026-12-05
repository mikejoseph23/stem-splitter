namespace StemSplitter.Core.Audio;

/// <summary>Which file extensions are audio at all (so a failed open can say "this format needs ffmpeg" and not "this is not audio").</summary>
public static class AudioFormats
{
    private static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".wav", ".wave", ".flac", ".m4a", ".m4b", ".mp4", ".aac", ".alac", ".aif", ".aiff", ".aifc", ".caf",
        ".ogg", ".oga", ".opus", ".wma", ".ape", ".wv", ".mka", ".webm", ".mov", ".ac3", ".dts", ".amr", ".au", ".mp2", ".mpc", ".tta",
    };

    /// <summary>True for an extension (with its dot) that names an audio or audio-bearing container.</summary>
    public static bool IsKnownAudio(string extension) => Known.Contains(extension);

    /// <summary>The upper-case name of a file's format for a sentence (<c>M4A</c>), or empty when it has no extension.</summary>
    public static string Label(string path) => FileNames.Suffix(path).TrimStart('.').ToUpperInvariant();
}
