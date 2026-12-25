using System.Text.RegularExpressions;

namespace StemSplitter.Core.LocalApi;

/// <summary>The song id pattern of <c>docs/library-format.md</c>, "Song ids": the only value from a client that reaches the disk.</summary>
public static partial class SongIds
{
    /// <summary>True when the whole text is a song id. A trailing line feed is not (<c>\z</c>, not <c>$</c>).</summary>
    public static bool IsValid(string? id) => id is not null && Pattern().IsMatch(id);

    [GeneratedRegex(@"\A(?:(?:[0-9a-f]{16}|live[0-9a-f]{12})-[A-Za-z0-9][A-Za-z0-9._-]{0,63}|parts[0-9a-f]{12}-none)\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
