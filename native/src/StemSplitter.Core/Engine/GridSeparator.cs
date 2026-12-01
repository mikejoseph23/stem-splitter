using StemSplitter.Core.Audio;

namespace StemSplitter.Core.Engine;

/// <summary>
/// The portable separator: normalization, the 0.75-stride window grid, triangular blending and chunking, built on any
/// <see cref="IWindowModel"/>. The grid rules are in the native plan's Contracts section; <c>stem_splitter/engine.py</c>
/// is normative. <b>Scaffold only:</b> the implementation arrives in M4.
/// </summary>
public sealed class GridSeparator : ISeparator
{
    private readonly IWindowModel _model;

    /// <summary>Builds a separator over a model. The caller owns the model.</summary>
    public GridSeparator(IWindowModel model) => _model = model;

    /// <inheritdoc />
    public string Name => _model.Descriptor.Id;

    /// <inheritdoc />
    public IReadOnlyList<string> Sources => _model.Descriptor.Sources;

    /// <inheritdoc />
    public PreparedTrack Prepare(AudioBuffer wav) =>
        throw new NotImplementedException("GridSeparator.Prepare is implemented in M4.");

    /// <inheritdoc />
    public void SeparateChunk(PreparedTrack track, ChunkPlan plan, int index, Span<float> dest) =>
        throw new NotImplementedException("GridSeparator.SeparateChunk is implemented in M4.");
}
