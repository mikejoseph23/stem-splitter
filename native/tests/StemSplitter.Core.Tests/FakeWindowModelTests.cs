using StemSplitter.Core.Engine;

namespace StemSplitter.Core.Tests;

public class FakeWindowModelTests
{
    [Fact]
    public void Stems_sum_back_to_the_mix()
    {
        using var model = new FakeWindowModel();
        int per = 2 * FakeWindowModel.Segment;
        var mix = new float[per];
        for (int i = 0; i < per; i++) mix[i] = MathF.Sin(i * 0.001f);
        var stems = new float[4 * per];

        model.Infer(mix, stems);

        for (int i = 0; i < per; i += 997)
        {
            float sum = 0;
            for (int s = 0; s < 4; s++) sum += stems[s * per + i];
            Assert.Equal(mix[i], sum, 6);
        }
    }

    [Fact]
    public void Wrong_buffer_sizes_are_rejected()
    {
        using var model = new FakeWindowModel();
        Assert.Throws<ArgumentException>(() => model.Infer(new float[10], new float[10]));
    }
}
