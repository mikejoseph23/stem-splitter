namespace StemSplitter.Core.Engine;

/// <summary>What a model is and what shape it takes.</summary>
/// <param name="Id">Model id such as <c>htdemucs</c>; equals the Python model name and the suffix of library track ids.</param>
/// <param name="Sources">Stem names in model order, such as drums, bass, other, vocals.</param>
/// <param name="SampleRate">44100.</param>
/// <param name="Channels">2.</param>
/// <param name="SegmentSamples">The fixed window length: 343980 (7.8 s).</param>
/// <param name="EngineKind">"python" or the route id chosen by the engine spike.</param>
public sealed record ModelDescriptor(
    string Id,
    IReadOnlyList<string> Sources,
    int SampleRate,
    int Channels,
    int SegmentSamples,
    string EngineKind);
