using StemSplitter.Core.Localization;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Library;

/// <summary>
/// Which folder this run of the program uses for its songs, and whether it moves songs there from the folder of versions
/// up to 2.1.1 (<c>docs/library-format.md</c>, "Moving older libraries"). Decided once per run.
/// </summary>
/// <param name="Root">The library folder in use.</param>
/// <param name="IsShared">True for a format 3 library, false for a plain folder of songs.</param>
/// <param name="OtherSongs">The folder of song folders that is not in use but can hold songs; null when there is none.</param>
/// <param name="MoveFrom">The older folder to move songs from in this run, or null.</param>
/// <param name="Problem">One sentence for the person when songs can't be moved for lack of space, else null.</param>
public sealed record LibraryPlace(string Root, bool IsShared, string? OtherSongs = null, string? MoveFrom = null, string? Problem = null)
{
    /// <summary>What must stay free besides the songs when they are copied to another drive.</summary>
    public const long SpareBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>
    /// The format 3 library where other apps look for this one: the one in use, or the one the songs could not be moved to
    /// for lack of space, so that those apps can be told. Null when this run has nothing to do with a shared library.
    /// </summary>
    public string? SharedRoot => IsShared ? Root : Problem is null ? null : Path.GetDirectoryName(OtherSongs);

    /// <summary>Decides between the two usual folders. Changes nothing except an empty probe folder that goes away again.</summary>
    /// <param name="shared">The shared library's usual folder, which need not exist.</param>
    /// <param name="older">The older library's usual folder, which need not exist.</param>
    /// <param name="moves">
    /// True in the one program that moves songs. Any other uses the folder with more split songs, so that nobody's songs
    /// are out of sight only because the app has not run yet.
    /// </param>
    /// <param name="files">The file operations of this system.</param>
    public static LibraryPlace Choose(string shared, string older, bool moves, ILibraryFiles files)
    {
        string songs = Path.Combine(shared, LibraryFormat.SongsFolder);
        var toMove = SongsIn(older);
        var stay = new LibraryPlace(shared, true, older);
        if (toMove.Count > 0 && toMove.Count > SongsIn(songs).Count) stay = new LibraryPlace(older, false, songs);
        if (!moves) return stay;

        var unfinished = Folders(older, Live.LiveSessionFolder.Prefix + "*");
        if (toMove.Count + unfinished.Count > 0)
        {
            string drive = NearestFolder(shared);
            if (!files.SameDrive(older, drive))
            {
                long needed = toMove.Concat(unfinished).Sum(folder => SizeOf(folder)) + SpareBytes;
                if (files.FreeBytes(drive) is { } free && free < needed)
                    return stay with { Problem = CoreText.Format("Library.NoSpaceToMove", Math.Ceiling((needed - free) / 1e8) / 10) };
            }
        }
        return new LibraryPlace(shared, true, older, MoveFrom: older);
    }

    /// <summary>The folders in <paramref name="folder"/> that hold a song with a usable <c>meta.json</c>.</summary>
    private static List<string> SongsIn(string folder) =>
        Folders(folder, "*").Where(f => SongIds.IsSong(Path.GetFileName(f)) && !File.Exists(Path.Combine(f, LibraryFormat.DeletedFile)) && SongReader.HasUsableMeta(f)).ToList();

    private static IReadOnlyList<string> Folders(string folder, string pattern)
    {
        try { return Directory.Exists(folder) ? Directory.GetDirectories(folder, pattern) : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static string NearestFolder(string folder)
    {
        while (!Directory.Exists(folder) && Path.GetDirectoryName(folder) is { Length: > 0 } parent) folder = parent;
        return folder;
    }

    private static long SizeOf(string folder)
    {
        try { return new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }
}
