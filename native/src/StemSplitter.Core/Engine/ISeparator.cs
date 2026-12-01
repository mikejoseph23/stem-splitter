using StemSplitter.Core.Audio;

namespace StemSplitter.Core.Engine;

/// <summary>A whole track, normalized once, ready to be separated chunk by chunk.</summary>
/// <param name="Mix">What the separator feeds its model: the whole-track normalized mix, planar float32 [2, N] at 44.1 kHz (as <c>PreparedTrack.mix</c> in <c>engine.py</c>). Output maps back with <c>out * std + mean</c>.</param>
/// <param name="Mean">Mean of the mono mix, computed in float64 over the whole track.</param>
/// <param name="Std">Unbiased standard deviation of the mono mix (1 when below 1e-8 or not finite).</param>
public sealed record PreparedTrack(AudioBuffer Mix, double Mean, double Std);

/// <summary>
/// Turns a track into stems one chunk at a time. Stateless: any chunk in any order gives the same result whatever
/// ran before, which is what lets the job manager serve seeks, resume and reprioritize.
/// </summary>
public interface ISeparator
{
    /// <summary>Model name, for example <c>htdemucs</c>.</summary>
    string Name { get; }

    /// <summary>Stem names in output order.</summary>
    IReadOnlyList<string> Sources { get; }

    /// <summary>Normalizes the whole track once. <paramref name="wav"/> is float32 [2, N] at 44.1 kHz.</summary>
    PreparedTrack Prepare(AudioBuffer wav);

    /// <summary>Separates one chunk into <paramref name="dest"/>: planar <c>[S * 2 * n]</c> where n is the chunk's length.</summary>
    void SeparateChunk(PreparedTrack track, ChunkPlan plan, int index, Span<float> dest);
}
