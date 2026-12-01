using System.Text.Json;
using System.Text.Json.Serialization;

namespace StemSplitter.Core.Hardware;

/// <summary>JSON settings shared by everything in this folder that writes JSON: camelCase names, enums as words.</summary>
internal static class HardwareJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };
}

/// <summary>The two hardware tiers. Decided by measurement, never by device name.</summary>
public enum HardwareTier
{
    /// <summary>Fast enough to play while it splits and to run live capture.</summary>
    Gpu,

    /// <summary>Split first, then play; live capture is refused.</summary>
    Cpu,
}

/// <summary>What a calibration or benchmark timed: a cold and a warm chunk of the same length.</summary>
/// <param name="ChunkSeconds">Length of the chunk of audio, 10.</param>
/// <param name="ColdChunkSeconds">Time to separate the first chunk.</param>
/// <param name="WarmChunkSeconds">Time to separate the next one.</param>
public readonly record struct TierMeasurement(double ChunkSeconds, double ColdChunkSeconds, double WarmChunkSeconds)
{
    /// <summary>Seconds of audio separated per second of wall time, warm. 0 when the timer read no time at all (a broken clock, not an infinitely fast machine).</summary>
    public double RealtimeFactor => WarmChunkSeconds <= 0 ? 0 : ChunkSeconds / WarmChunkSeconds;
}

/// <summary>
/// The rule from the plan's Hardware tiers: GPU tier is at least 3x realtime and a warm 10 s chunk in 3 s or less
/// (the v1 gate). Everything else is the CPU tier.
/// </summary>
public static class TierClassifier
{
    /// <summary>Minimum warm realtime factor for the GPU tier.</summary>
    public const double MinRealtimeFactor = 3.0;

    /// <summary>Maximum seconds for a warm 10 s chunk in the GPU tier.</summary>
    public const double MaxWarmChunkSeconds = 3.0;

    /// <summary>The chunk length both numbers refer to.</summary>
    public const double ChunkSeconds = 10.0;

    /// <summary>Classifies a measurement. A measurement of a chunk of another length is scaled to 10 s first.</summary>
    public static HardwareTier Classify(TierMeasurement m)
    {
        if (m.ChunkSeconds <= 0 || m.WarmChunkSeconds <= 0) return HardwareTier.Cpu;
        double warmFor10s = m.WarmChunkSeconds * (ChunkSeconds / m.ChunkSeconds);
        return m.RealtimeFactor >= MinRealtimeFactor && warmFor10s <= MaxWarmChunkSeconds ? HardwareTier.Gpu : HardwareTier.Cpu;
    }
}
