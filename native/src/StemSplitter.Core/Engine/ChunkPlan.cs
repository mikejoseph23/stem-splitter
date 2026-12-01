namespace StemSplitter.Core.Engine;

/// <summary>
/// Fixed-size chunks over a track; the last chunk may be shorter. Same rules as <c>ChunkPlan</c> in
/// <c>stem_splitter/engine.py</c>, which is the normative reference.
/// </summary>
public readonly record struct ChunkPlan
{
    /// <summary>Validates and builds a plan.</summary>
    public ChunkPlan(long numSamples, int chunkSamples)
    {
        if (chunkSamples <= 0) throw new ArgumentOutOfRangeException(nameof(chunkSamples), $"chunk_samples must be positive, got {chunkSamples}");
        if (numSamples < 0) throw new ArgumentOutOfRangeException(nameof(numSamples), $"num_samples must not be negative, got {numSamples}");
        NumSamples = numSamples;
        ChunkSamples = chunkSamples;
    }

    /// <summary>Total samples per channel in the track.</summary>
    public long NumSamples { get; }

    /// <summary>Chunk length in samples; fixed for a track.</summary>
    public int ChunkSamples { get; }

    /// <summary>Number of chunks (ceiling division).</summary>
    public int NumChunks => checked((int)((NumSamples + ChunkSamples - 1) / ChunkSamples));

    /// <summary><c>[start, end)</c> in samples for chunk <paramref name="index"/>.</summary>
    public (long Start, long End) Bounds(int index)
    {
        if (index < 0 || index >= NumChunks)
            throw new ArgumentOutOfRangeException(nameof(index), $"chunk {index} out of range (track has {NumChunks})");
        long start = (long)index * ChunkSamples;
        return (start, Math.Min(start + ChunkSamples, NumSamples));
    }

    /// <summary>Index of the chunk holding <paramref name="sample"/> (for seeks).</summary>
    public int ChunkAt(long sample)
    {
        if (sample < 0 || sample >= NumSamples)
            throw new ArgumentOutOfRangeException(nameof(sample), $"sample {sample} outside track of {NumSamples}");
        return checked((int)(sample / ChunkSamples));
    }
}
