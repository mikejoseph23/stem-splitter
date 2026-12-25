using StemSplitter.Core.Audio;

namespace StemSplitter.Core.Library;

/// <summary>What kind of audio a track holds.</summary>
public enum TrackKind
{
    /// <summary>A file the user opened (the default).</summary>
    File,

    /// <summary>A recorded live session.</summary>
    Capture,
}

/// <summary>
/// A track as the library describes it: the web API's TrackInfo (<c>id</c> through <c>complete</c>) plus the format 2
/// extras. <see cref="ChunksReady"/> is a snapshot; ask the library again for a fresh one.
/// </summary>
public sealed record TrackInfo(
    string Id,
    string Title,
    string Model,
    IReadOnlyList<string> Sources,
    int SampleRate,
    int Channels,
    long NumSamples,
    int ChunkSamples,
    int NumChunks,
    IReadOnlyList<bool> ChunksReady,
    TrackKind Kind,
    bool Pinned,
    int Format,
    double Created)
{
    /// <summary>Length in seconds.</summary>
    public double Duration => (double)NumSamples / SampleRate;

    /// <summary>True when every chunk is separated.</summary>
    public bool Complete => ChunksReady.All(r => r);

    /// <summary>Number of chunks separated so far.</summary>
    public int ReadyCount => ChunksReady.Count(r => r);

    /// <summary>Written in a format newer than this version knows: it can be played, not changed.</summary>
    public bool IsNewer => Format > LibraryFormat.FormatVersion;

    /// <summary>The chunks' sample plan.</summary>
    public Engine.ChunkPlan Plan => new(NumSamples, ChunkSamples);
}

/// <summary>What <see cref="StemLibrary.CreateTrack"/> needs to register a track.</summary>
/// <param name="Id">The track id: see <see cref="StemLibrary.TrackIdForFile"/> and <see cref="StemLibrary.NewCaptureTrackId"/>.</param>
/// <param name="Title">Display title.</param>
/// <param name="Model">Model id (<c>htdemucs</c>).</param>
/// <param name="Sources">Stem names in storage order.</param>
/// <param name="NumSamples">Samples per channel in the whole track; greater than zero.</param>
/// <param name="SourcePath">The original audio file; copied into the track folder.</param>
/// <param name="ChunkSamples">Samples per chunk; fixed for the life of the track.</param>
/// <param name="Kind">File or captured session.</param>
/// <param name="Pinned">True to keep the track out of eviction.</param>
/// <param name="SampleRate">Samples per second (44100).</param>
/// <param name="Channels">Channels (2).</param>
/// <param name="Artist">Artist for <c>song.json</c> of a format 3 library, if known.</param>
/// <param name="SongTitle">Title without the artist for <c>song.json</c>; <paramref name="Title"/> when null.</param>
/// <param name="Decoder">Which decoder made the samples that will be separated; null leaves the <c>decoder</c> file alone.</param>
public sealed record NewTrack(
    string Id,
    string Title,
    string Model,
    IReadOnlyList<string> Sources,
    long NumSamples,
    string SourcePath,
    int ChunkSamples = StemLibraryOptions.DefaultChunkSamples,
    TrackKind Kind = TrackKind.File,
    bool Pinned = false,
    int SampleRate = 44100,
    int Channels = 2,
    string? Artist = null,
    string? SongTitle = null,
    DecoderKind? Decoder = null);

/// <summary>Who holds a track's writer lock, from this process's point of view.</summary>
public enum LockState
{
    /// <summary>No lock file.</summary>
    None,

    /// <summary>This library instance holds it.</summary>
    Mine,

    /// <summary>A live lock held by someone else.</summary>
    Other,

    /// <summary>A lock not refreshed for longer than the staleness limit; it may be taken over.</summary>
    Stale,
}

/// <summary>The waveform overview of the original mix: <see cref="Buckets"/> minimum and maximum values.</summary>
public sealed record Peaks(int Buckets, IReadOnlyList<double> Min, IReadOnlyList<double> Max);
