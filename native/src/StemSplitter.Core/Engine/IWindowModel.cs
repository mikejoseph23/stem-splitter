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

/// <summary>
/// Optional: an engine that can say which processors it computes on (Core ML's compute units, say). Benchmark reports
/// carry it; an engine that does not implement it reports nothing there.
/// </summary>
public interface IDescribesCompute
{
    /// <summary>A short name such as <c>cpuAndGPU</c>, <c>directml</c> or <c>cpu</c>.</summary>
    string ComputeUnits { get; }

    /// <summary>
    /// Why the engine computes there when it is not where it would normally (the ONNX engine's DirectML self-check failed
    /// and the CPU runs instead), as one sentence a user can read; null otherwise.
    /// </summary>
    string? ComputeNote => null;
}

/// <summary>Where an engine computes, for <c>doctor</c> and <c>status</c>.</summary>
/// <param name="Units">As <see cref="IDescribesCompute.ComputeUnits"/>: <c>cpuAndGPU</c>, <c>directml</c>, <c>cpu</c>.</param>
/// <param name="Note">As <see cref="IDescribesCompute.ComputeNote"/>, or null.</param>
public sealed record EngineCompute(string Units, string? Note = null)
{
    /// <summary>What a model says about itself, or null when it does not describe its compute.</summary>
    public static EngineCompute? Of(IWindowModel model) =>
        model is IDescribesCompute d ? new EngineCompute(d.ComputeUnits, d.ComputeNote) : null;
}
