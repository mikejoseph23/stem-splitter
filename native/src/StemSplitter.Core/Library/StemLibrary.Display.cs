namespace StemSplitter.Core.Library;

/// <summary>What the songs use on disk. A person's kept songs don't count towards the limit.</summary>
/// <param name="KeptBytes">Kept songs, live sessions included.</param>
/// <param name="OtherBytes">Every other song: what the clean-up keeps under <paramref name="MaxBytes"/>.</param>
/// <param name="MaxBytes">The limit for the other songs.</param>
public sealed record LibrarySpace(long KeptBytes, long OtherBytes, long MaxBytes);

/// <summary>What the songs use, altogether and one by one, from one reading of the files.</summary>
/// <param name="Space">The totals.</param>
/// <param name="SongBytes">Each song's size by its id.</param>
public sealed record LibraryUsage(LibrarySpace Space, IReadOnlyDictionary<string, long> SongBytes);

/// <summary>What a list says about a song besides its split.</summary>
/// <param name="Kept">Never cleaned up to save space.</param>
/// <param name="AddedByOtherApp">Play Music Online put it into the library.</param>
/// <param name="HasOwnWork">It has added parts or saved versions.</param>
public sealed record SongMarks(bool Kept, bool AddedByOtherApp, bool HasOwnWork);

public sealed partial class StemLibrary
{
    /// <summary>The word for Play Music Online in <c>added_by</c>.</summary>
    private const string OtherApp = "pmo";

    /// <summary>Other apps can use this library too (a format 3 library, not a plain folder).</summary>
    public bool IsShared => Options.Layout == LibraryLayout.Shared;

    /// <summary>What the songs use now. Reads the size of every file, so ask for it when somebody looks.</summary>
    public LibraryUsage Usage()
    {
        lock (_gate)
        {
            long kept = 0, other = 0;
            var sizes = SongSizes(_ => true);
            foreach (var (id, bytes) in sizes)
            {
                if (IsKept(id)) kept += bytes;
                else other += bytes;
            }
            return new LibraryUsage(new LibrarySpace(kept, other, Options.MaxBytes), sizes);
        }
    }

    /// <summary>What a list says about a song. Cheap enough for every row.</summary>
    public SongMarks MarksOf(string id)
    {
        lock (_gate)
        {
            if (!IsPresent(id)) return new SongMarks(false, false, false);
            string folder = Dir(id);
            JsonFile.Read(Path.Combine(folder, LibraryFormat.SongFile), out var song);
            return new SongMarks(
                IsKept(id),
                JsonFile.Text(song?["added_by"]) == OtherApp,
                HasAnything(Path.Combine(folder, LibraryFormat.PartsFolder)) || HasAnything(Path.Combine(folder, LibraryFormat.MixesFolder)));
        }
    }
}
