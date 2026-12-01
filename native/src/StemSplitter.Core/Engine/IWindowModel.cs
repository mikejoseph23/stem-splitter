namespace StemSplitter.Core.Engine;

/// <summary>
/// The engine seam: one fixed 7.8 s stereo window in, all stems out. Everything around it (normalization, the window
/// grid, blending, chunking) is portable code in Core and is the same for every engine.
/// </summary>
public interface IWindowModel : IDisposable
{
    /// <summary>What this model is.</summary>
    ModelDescriptor Descriptor { get; }

    /// <summary>
    /// Runs one window. One call at a time; the same input gives the same output.
    /// </summary>
    /// <param name="mix">Planar float32 <c>[2 * SegmentSamples]</c>, already normalized.</param>
    /// <param name="stems">Planar float32 <c>[S * 2 * SegmentSamples]</c>, normalized.</param>
    void Infer(ReadOnlySpan<float> mix, Span<float> stems);
}
