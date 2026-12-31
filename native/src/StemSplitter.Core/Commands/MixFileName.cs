using System.Text;

namespace StemSplitter.Core.Commands;

/// <summary>
/// What one mixed file is called: the song's title and, in brackets, what was left out or what is left, whichever list is
/// shorter. "Song (no vocals).wav", "Song (no bass or vocals).wav", "Song (vocals only).wav", "Song (all stems).wav".
/// Always English, as the names of the separate files are.
/// </summary>
public static class MixFileName
{
    /// <summary>
    /// The longest name, in UTF-8 bytes. File systems stop at 255 (bytes on Linux, characters elsewhere); the rest is room
    /// for the endings encoders give a file while they write it.
    /// </summary>
    public const int MaxBytes = 240;

    /// <summary>What the mix is, in words, with the stems in the song's order; empty when nothing is chosen.</summary>
    public static string Label(IReadOnlyList<string> sources, IReadOnlyCollection<string> chosen)
    {
        var kept = sources.Where(chosen.Contains).ToList();
        var left = sources.Where(s => !chosen.Contains(s)).ToList();
        if (kept.Count == 0) return string.Empty;
        if (left.Count == 0) return "all stems";
        return left.Count <= kept.Count ? $"no {List(left, "or")}" : $"{List(kept, "and")} only";
    }

    /// <summary>The end of the name, which says what the mix is and is never cut: <c> (no vocals).wav</c>.</summary>
    public static string Ending(IReadOnlyList<string> sources, IReadOnlyCollection<string> chosen, ExportFormat format) =>
        $" {StemExporter.SafeName($"({Label(sources, chosen)})")}.{format.Extension()}";

    /// <summary>The whole name, safe on every OS. A title too long for a file name is cut.</summary>
    public static string For(string title, IReadOnlyList<string> sources, IReadOnlyCollection<string> chosen, ExportFormat format)
    {
        string ending = Ending(sources, chosen, format);
        // The bracket keeps SafeName from trimming dots that are not at the end of this name ("Song... (no vocals)").
        string start = string.IsNullOrWhiteSpace(title) ? "track" : StemExporter.SafeName(title + "(")[..^1];
        return Cut(start, MaxBytes - Encoding.UTF8.GetByteCount(ending)) + ending;
    }

    private static string Cut(string text, int maxBytes)
    {
        if (Encoding.UTF8.GetByteCount(text) <= maxBytes) return text;
        int bytes = 0, length = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if ((bytes += rune.Utf8SequenceLength) > maxBytes) break;
            length += rune.Utf16SequenceLength;
        }
        return text[..length].TrimEnd();
    }

    private static string List(List<string> words, string last) =>
        words.Count == 1 ? words[0] : $"{string.Join(", ", words.SkipLast(1))} {last} {words[^1]}";
}
