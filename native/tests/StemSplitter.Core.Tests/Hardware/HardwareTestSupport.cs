using StemSplitter.Core.Engine;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Tests.Hardware;

/// <summary>A model that takes a set time per window by moving a <see cref="ManualClock"/>, so timings are exact.</summary>
internal sealed class SlowFakeModel : IWindowModel
{
    private readonly FakeWindowModel _inner;
    private readonly ManualClock _clock;
    private readonly TimeSpan _perWindow;

    public SlowFakeModel(ManualClock clock, TimeSpan perWindow, string engine = "python", string id = "htdemucs")
    {
        _clock = clock;
        _perWindow = perWindow;
        _inner = new FakeWindowModel(id: id);
        Descriptor = _inner.Descriptor with { EngineKind = engine };
    }

    public ModelDescriptor Descriptor { get; }
    public int InferCount => _inner.InferCount;

    public void Infer(ReadOnlySpan<float> mix, Span<float> stems)
    {
        _inner.Infer(mix, stems);
        _clock.Advance(_perWindow);
    }

    public void Dispose() { }
}

internal sealed class FixedMachine(MachineInfo info) : IMachineInfoProvider
{
    public MachineInfo Info { get; set; } = info;
    public Task<MachineInfo> GetAsync(CancellationToken ct = default) => Task.FromResult(Info);
}
