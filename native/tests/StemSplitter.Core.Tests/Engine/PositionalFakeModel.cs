using StemSplitter.Core.Engine;

namespace StemSplitter.Core.Tests;

/// <summary>
/// The fake model behind the blend golden files: <c>y[k,c,i] = x[c,i] * a[k] + b[k] * t[i]</c> with
/// <c>a[k] = f32((k + 1) * 0.1)</c>, <c>b[k] = f32((k + 1) * 0.01)</c> and <c>t[i] = f32(i mod 97)</c>. The output depends
/// on where a sample sits in its window, so neighbouring windows disagree and a wrong weight, a wrong centered input
/// or a wrong trim changes the result (a model that only scales its input would hide all three).
/// Mirrors <c>positional_fake_model</c> in <c>scripts/make_golden.py</c>.
/// </summary>
internal sealed class PositionalFakeModel : IWindowModel
{
    private readonly float[] _a;
    private readonly float[] _b;
    private readonly float[] _t;

    public PositionalFakeModel(int segment, int sources = 4)
    {
        Descriptor = new ModelDescriptor("positional-fake", Enumerable.Range(0, sources).Select(k => $"s{k}").ToArray(), 44100, 2, segment, "fake");
        _a = Enumerable.Range(0, sources).Select(k => (float)((k + 1) * 0.1)).ToArray();
        _b = Enumerable.Range(0, sources).Select(k => (float)((k + 1) * 0.01)).ToArray();
        _t = Enumerable.Range(0, segment).Select(i => (float)(i % 97)).ToArray();
    }

    public ModelDescriptor Descriptor { get; }

    public int InferCount { get; private set; }

    public void Infer(ReadOnlySpan<float> mix, Span<float> stems)
    {
        int seg = Descriptor.SegmentSamples;
        for (int k = 0; k < Descriptor.Sources.Count; k++)
            for (int c = 0; c < 2; c++)
                for (int i = 0; i < seg; i++)
                {
                    float scaled = mix[c * seg + i] * _a[k];
                    float ramp = _b[k] * _t[i];
                    stems[(k * 2 + c) * seg + i] = scaled + ramp;
                }
        InferCount++;
    }

    public void Dispose() { }
}
