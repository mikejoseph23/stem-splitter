namespace StemSplitter.Core.Audio;

/// <summary>File-name pieces with the same rules as Python's <c>Path.stem</c> and <c>Path.suffix</c>.</summary>
public static class FileNames
{
    /// <summary>The name without its last extension. A leading dot or a trailing dot is not an extension.</summary>
    public static string Stem(string path)
    {
        var name = Path.GetFileName(path);
        int dot = name.LastIndexOf('.');
        return dot <= 0 || dot == name.Length - 1 ? name : name[..dot];
    }

    /// <summary>The last extension including its dot (<c>.m4a</c>), or empty when there is none.</summary>
    public static string Suffix(string path)
    {
        var name = Path.GetFileName(path);
        int dot = name.LastIndexOf('.');
        return dot <= 0 || dot == name.Length - 1 ? "" : name[dot..];
    }
}
