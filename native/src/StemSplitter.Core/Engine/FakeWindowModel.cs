namespace StemSplitter.Core.Engine;

/// <summary>
/// A model for tests and the fast lane: every stem is <c>mix / S</c>, so the stems always sum back to the input.
/// Matches <c>FakeSeparator</c> in the Python engine and the sidecar's <c>--fake</c> mode.
/// </summary>
public sealed class FakeWindowModel : IWindowModel
{
    /// <summary>The fixed window length every model uses.</summary>
    public const int Segment = 343980;

    /// <summary>The four Demucs sources, in model order.</summary>
    public static readonly IReadOnlyList<string> DefaultSources = Array.AsReadOnly(new[] { "drums", "bass", "other", "vocals" });

    /// <summary>Builds a fake with the given sources (default: the four Demucs sources) and window length.</summary>
    public FakeWindowModel(IReadOnlyList<string>? sources = null, string id = "htdemucs", int segmentSamples = Segment)
    {
        Descriptor = new ModelDescriptor(id, sources ?? DefaultSources, 44100, 2, segmentSamples, "fake");
    }

    /// <inheritdoc />
    public ModelDescriptor Descriptor { get; }

    /// <summary>How many times <see cref="Infer"/> has run.</summary>
    public int InferCount { get; private set; }

    /// <inheritdoc />
    public void Infer(ReadOnlySpan<float> mix, Span<float> stems)
    {
        int s = Descriptor.Sources.Count;
        int per = Descriptor.Channels * Descriptor.SegmentSamples;
        if (mix.Length != per) throw new ArgumentException($"Expected {per} mix samples, got {mix.Length}.", nameof(mix));
        if (stems.Length != s * per) throw new ArgumentException($"Expected {s * per} stem samples, got {stems.Length}.", nameof(stems));
        for (int k = 0; k < s; k++)
            for (int i = 0; i < per; i++)
                stems[k * per + i] = mix[i] / s;
        InferCount++;
    }

    /// <inheritdoc />
    public void Dispose() { }
}
