using System.Text.RegularExpressions;

namespace StemSplitter.Core.Library;

/// <summary>The ids of <c>docs/library-format.md</c>, "Song ids". Checked before an id is ever used as a folder name.</summary>
public static class SongIds
{
    private static readonly Regex Song = new(
        @"\A(?:(?:[0-9a-f]{16}|live[0-9a-f]{12})-[A-Za-z0-9][A-Za-z0-9._-]{0,63}|parts[0-9a-f]{12}-none)\z", RegexOptions.CultureInvariant);
    private static readonly Regex Item = new(@"\A[0-9a-f]{12}\z", RegexOptions.CultureInvariant);

    /// <summary>True for the id of a song.</summary>
    public static bool IsSong(string? id) => id is not null && Song.IsMatch(id);

    /// <summary>True for the id of a recorded live session.</summary>
    public static bool IsLiveSession(string? id) => id is not null && id.StartsWith("live", StringComparison.Ordinal) && IsSong(id);

    /// <summary>True for the id of an added part or a saved version.</summary>
    public static bool IsItem(string? id) => id is not null && Item.IsMatch(id);
}
