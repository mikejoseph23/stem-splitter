namespace StemSplitter.Core.Library;

/// <summary>How the songs lie in the library folder.</summary>
public enum LibraryLayout
{
    /// <summary>A plain folder of songs: <c>STEM_CACHE_DIR</c>, or the folder of versions up to 2.1.1 while its songs are not moved.</summary>
    Plain,

    /// <summary>A format 3 library: <c>library.json</c>, and the songs in <c>songs/</c>.</summary>
    Shared,
}

/// <summary>What this version may do with the library, from <c>library.json</c>. A plain folder is always read and write.</summary>
public enum LibraryAccess
{
    /// <summary>Everything.</summary>
    ReadWrite,

    /// <summary>A newer app wrote it: read only, no writes at all.</summary>
    ReadOnly,

    /// <summary>A newer app wrote it and this version cannot read it.</summary>
    TooNew,

    /// <summary><c>library.json</c> is damaged, or cannot be opened just now.</summary>
    Unreadable,
}

/// <summary>Tunables for <see cref="StemLibrary"/>. The defaults are the values in <c>docs/library-format.md</c>.</summary>
public sealed record StemLibraryOptions
{
    /// <summary>Ten seconds at 44.1 kHz.</summary>
    public const int DefaultChunkSamples = 10 * 44100;

    /// <summary>The library cap: 20 GB.</summary>
    public const long DefaultMaxBytes = 20L * 1024 * 1024 * 1024;

    /// <summary>Plain folder or format 3 library.</summary>
    public LibraryLayout Layout { get; init; } = LibraryLayout.Plain;

    /// <summary>
    /// The folder of song folders that is not this library but can hold songs too: the older one while songs are moved, or
    /// the shared one while the older one is in use. Null when there is only one. See <see cref="LibraryPlace"/>.
    /// </summary>
    public string? OtherSongs { get; init; }

    /// <summary>One sentence for the person when songs could not be moved (<see cref="LibraryPlace.Problem"/>).</summary>
    public string? PlaceProblem { get; init; }

    /// <summary>
    /// How long a deleted song's folder stays, so every app can close its files. Null: 3 seconds in a format 3 library,
    /// none in a plain folder.
    /// </summary>
    public TimeSpan? DeleteGrace { get; init; }

    /// <summary>How long adding a song waits for its deleted predecessor to go before finishing that deletion itself (10 seconds).</summary>
    public TimeSpan AddWait { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>How often a refused deletion is tried again (30 seconds).</summary>
    public TimeSpan DeleteRetry { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The cap eviction works down to.</summary>
    public long MaxBytes { get; init; } = DefaultMaxBytes;

    /// <summary>A track used this recently is never evicted (5 minutes).</summary>
    public TimeSpan RecentUse { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>A lock not refreshed for longer than this may be taken over (60 seconds).</summary>
    public TimeSpan LockStale { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How often a held lock is refreshed, whether or not chunks are progressing (5 seconds; the format asks for 10 at most).</summary>
    public TimeSpan LockHeartbeat { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>A plain folder with no lock, <c>song.json</c> or <c>meta.json</c> younger than this is a create in flight (5 seconds).</summary>
    public TimeSpan CreateGrace { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The name written into <c>writer.lock</c> for diagnostics.</summary>
    public string AppName { get; init; } = "stem-splitter";
}
