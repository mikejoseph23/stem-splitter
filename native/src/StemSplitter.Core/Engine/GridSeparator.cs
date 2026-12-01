using System.Buffers;
using StemSplitter.Core.Audio;

namespace StemSplitter.Core.Engine;

/// <summary>
/// The portable separator: normalization, the 0.75-stride window grid, triangular blending and chunking, built on any
/// <see cref="IWindowModel"/>. The grid rules are in the native plan's Contracts section; <c>stem_splitter/engine.py</c>
/// (<c>DemucsSeparator</c>, crossfade seam) is normative.
/// </summary>
/// <remarks>
/// Stateless: a chunk's result depends only on the track and the chunk, never on what ran before, so chunks can be
/// separated in any order (seeks, resume, reprioritizing) and a chunked track equals a whole-file pass. The model
/// takes one call at a time, so concurrent callers queue on it. Each chunk runs every window that touches it; the
/// windows shared with a neighbouring chunk are recomputed, which is what keeps the two chunks identical there.
/// </remarks>
public sealed class GridSeparator : ISeparator
{
    private readonly IWindowModel _model;
    private readonly int _segment;
    private readonly int _channels;
    private readonly float[] _weights;
    private readonly object _modelGate = new();

    /// <summary>Builds a separator over a model. The caller owns the model.</summary>
    public GridSeparator(IWindowModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        _model = model;
        _segment = model.Descriptor.SegmentSamples;
        _channels = model.Descriptor.Channels;
        _weights = WindowGrid.Weights(_segment);
    }

    /// <inheritdoc />
    public string Name => _model.Descriptor.Id;

    /// <inheritdoc />
    public IReadOnlyList<string> Sources => _model.Descriptor.Sources;

    /// <inheritdoc />
    public PreparedTrack Prepare(AudioBuffer wav)
    {
        ArgumentNullException.ThrowIfNull(wav);
        if (wav.Channels != _channels)
            throw new ArgumentException($"Expected float32 [{_channels}, N], got {wav.Channels} channels.", nameof(wav));
        if (wav.Length == 0) throw new ArgumentException("The track is empty.", nameof(wav));
        var stats = Normalization.Measure(wav);
        return new PreparedTrack(Normalization.Normalize(wav, stats), stats.Mean, stats.Std);
    }

    /// <inheritdoc />
    public void SeparateChunk(PreparedTrack track, ChunkPlan plan, int index, Span<float> dest)
    {
        ArgumentNullException.ThrowIfNull(track);
        if (plan.NumSamples != track.Mix.Length)
            throw new ArgumentException($"The plan covers {plan.NumSamples} samples but the track has {track.Mix.Length}.", nameof(plan));
        var (start, end) = plan.Bounds(index);
        int n = checked((int)(end - start));
        int stems = Sources.Count;
        if (dest.Length != stems * _channels * n)
            throw new ArgumentException($"Expected {stems * _channels * n} output samples for chunk {index}, got {dest.Length}.", nameof(dest));

        long numSamples = track.Mix.Length;
        var mix = (ReadOnlySpan<float>)track.Mix.Data;
        var blender = new WindowBlender(stems, _channels, _segment, _weights, start, end);

        int inputLength = _channels * _segment;
        int outputLength = stems * inputLength;
        var pool = ArrayPool<float>.Shared;
        float[] input = pool.Rent(inputLength);
        float[] output = pool.Rent(outputLength);
        try
        {
            foreach (var window in WindowGrid.WindowsForRange(numSamples, start, end, _segment))
            {
                WindowGrid.FillInput(mix, numSamples, _channels, window, _segment, input.AsSpan(0, inputLength));
                lock (_modelGate)
                    _model.Infer(input.AsSpan(0, inputLength), output.AsSpan(0, outputLength));
                blender.Add(window, output.AsSpan(0, outputLength));
            }
            blender.Finish(dest);
        }
        finally
        {
            pool.Return(input);
            pool.Return(output);
        }
        Normalization.Denormalize(dest, new NormalizationStats(track.Mean, track.Std));
    }
}
