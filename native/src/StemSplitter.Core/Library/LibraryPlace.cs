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
/// <param name="Usual">The shared library's usual folder, whether it exists or not; null when a variable named the folder in use.</param>
/// <param name="Sharing">Sharing was on when this was decided. False: the shared folder is left alone and nothing moves.</param>
public sealed record LibraryPlace(string Root, bool IsShared, string? OtherSongs = null, string? MoveFrom = null, string? Problem = null,
    string? Usual = null, bool Sharing = false)
{
    /// <summary>What must stay free besides the songs when they are copied to another drive.</summary>
    public const long SpareBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>
    /// The format 3 library where other apps look for this one: the one in use, else its usual folder, so that those apps can
    /// be told that sharing is off or that the songs don't fit. Null when a variable named a plain folder.
    /// </summary>
    public string? SharedRoot => IsShared ? Root : Usual;

    /// <summary>
    /// Whether the person shares the songs of the library in <paramref name="shared"/>: the file <c>sharing-on</c>, or a song
    /// with a usable <c>meta.json</c>, which only Stem Splitter writes and there only while sharing is on. That the folder
    /// exists says nothing: Play Music Online makes it too.
    /// </summary>
    public static bool IsSharingOn(string shared) =>
        File.Exists(Path.Combine(shared, LibraryFormat.SharingFile)) || SongsIn(Path.Combine(shared, LibraryFormat.SongsFolder)).Any();

    /// <summary>
    /// Decides between the two usual folders. While sharing is off it is always the older one, and nothing is touched. While
    /// it is on, this changes nothing except an empty probe folder that goes away again.
    /// </summary>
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
        if (!IsSharingOn(shared)) return new LibraryPlace(older, false, songs, Usual: shared);

        var toMove = SongsIn(older).ToList();
        var stay = new LibraryPlace(shared, true, older, Usual: shared, Sharing: true);
        if (toMove.Count > 0 && toMove.Count > SongsIn(songs).Count()) stay = stay with { Root = older, IsShared = false, OtherSongs = songs };
        if (!moves) return stay;
        return MissingBytes(shared, older, files) is { } missing
            ? stay with { Problem = CoreText.Format("Library.NoSpaceToMove", Gigabytes(missing)) }
            : new LibraryPlace(shared, true, older, MoveFrom: older, Usual: shared, Sharing: true);
    }

    /// <summary>What the older folder holds that would move, for the question before it does. Only reads.</summary>
    public static (int Songs, long Bytes) ToMove(string older)
    {
        var songs = SongsIn(older).ToList();
        return (songs.Count, songs.Sum(SizeOf));
    }

    /// <summary>
    /// How many bytes are missing on the drive of <paramref name="shared"/> to copy the older songs there, or null when they
    /// fit or no copy is needed. Leaves nothing behind.
    /// </summary>
    internal static long? MissingBytes(string shared, string older, ILibraryFiles files)
    {
        var toMove = SongsIn(older).Concat(Folders(older, Live.LiveSessionFolder.Prefix + "*")).ToList();
        if (toMove.Count == 0) return null;
        string drive = NearestFolder(shared);
        if (files.SameDrive(older, drive)) return null;
        long needed = toMove.Sum(SizeOf) + SpareBytes;
        return files.FreeBytes(drive) is { } free && free < needed ? needed - free : null;
    }

    /// <summary>Gigabytes to free, rounded up to a tenth.</summary>
    internal static double Gigabytes(long missing) => Math.Ceiling(missing / 1e8) / 10;

    /// <summary>The folders in <paramref name="folder"/> that hold a song with a usable <c>meta.json</c>.</summary>
    private static IEnumerable<string> SongsIn(string folder) =>
        Folders(folder, "*").Where(f => SongIds.IsSong(Path.GetFileName(f)) && !File.Exists(Path.Combine(f, LibraryFormat.DeletedFile)) && SongReader.HasUsableMeta(f));

    private static IReadOnlyList<string> Folders(string folder, string pattern)
    {
        try { return Directory.Exists(folder) ? Directory.GetDirectories(folder, pattern) : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    internal static string NearestFolder(string folder)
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
