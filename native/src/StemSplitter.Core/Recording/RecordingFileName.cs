using System.Globalization;
using StemSplitter.Core.Commands;

namespace StemSplitter.Core.Recording;

/// <summary>The names recordings are saved under: <c>yyyy-MM-dd HH.mm.ss &lt;track title or source name&gt;.wav</c>.</summary>
public static class RecordingFileName
{
    /// <summary>The longest label kept, so the whole name stays well inside a file system's limit.</summary>
    public const int MaxLabelLength = 100;

    /// <summary>The file name for a recording that starts at <paramref name="utcNow"/>, with the time shown in <paramref name="zone"/>.</summary>
    /// <param name="utcNow">The start time.</param>
    /// <param name="zone">The zone the time is shown in.</param>
    /// <param name="label">The track title or source name; characters a file name cannot hold become underscores.</param>
    /// <param name="extension">With its dot.</param>
    public static string For(DateTimeOffset utcNow, TimeZoneInfo zone, string? label, string extension = ".wav")
    {
        string stamp = TimeZoneInfo.ConvertTime(utcNow, zone).ToString("yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture);
        string safe = StemExporter.SafeName(string.IsNullOrWhiteSpace(label) ? "Recording" : label);
        if (safe.Length > MaxLabelLength)
        {
            // Never cut a surrogate pair in half.
            int cut = char.IsHighSurrogate(safe[MaxLabelLength - 1]) ? MaxLabelLength - 1 : MaxLabelLength;
            safe = safe[..cut].TrimEnd('.', ' ');
            if (safe.Length == 0) safe = "Recording";
        }
        return $"{stamp} {safe}{extension}";
    }

    /// <summary>
    /// A path in <paramref name="folder"/> that does not exist yet: the plain name, or the name with " (2)", " (3)" and
    /// so on before the extension when two recordings start in the same second.
    /// </summary>
    public static string Unused(string folder, string fileName, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        string path = Path.Combine(folder, fileName);
        if (!exists(path)) return path;
        string stem = Path.GetFileNameWithoutExtension(fileName);
        string extension = Path.GetExtension(fileName);
        for (int n = 2; ; n++)
        {
            string candidate = Path.Combine(folder, $"{stem} ({n}){extension}");
            if (!exists(candidate)) return candidate;
        }
    }
}
