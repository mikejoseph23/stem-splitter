namespace StemSplitter.Core.Library;

/// <summary>Tunables for <see cref="StemLibrary"/>. The defaults are the values in <c>docs/library-format.md</c>.</summary>
public sealed record StemLibraryOptions
{
    /// <summary>Ten seconds at 44.1 kHz.</summary>
    public const int DefaultChunkSamples = 10 * 44100;

    /// <summary>The library cap: 20 GB.</summary>
    public const long DefaultMaxBytes = 20L * 1024 * 1024 * 1024;

    /// <summary>The cap eviction works down to.</summary>
    public long MaxBytes { get; init; } = DefaultMaxBytes;

    /// <summary>A track used this recently is never evicted (5 minutes).</summary>
    public TimeSpan RecentUse { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>A lock not refreshed for longer than this may be taken over (60 seconds).</summary>
    public TimeSpan LockStale { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How often a held lock is refreshed, whether or not chunks are progressing (5 seconds; the format asks for 10 at most).</summary>
    public TimeSpan LockHeartbeat { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>A folder with no lock and no <c>meta.json</c> younger than this is a create in flight (5 seconds).</summary>
    public TimeSpan CreateGrace { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The name written into <c>writer.lock</c> for diagnostics.</summary>
    public string AppName { get; init; } = "stem-splitter";
}
