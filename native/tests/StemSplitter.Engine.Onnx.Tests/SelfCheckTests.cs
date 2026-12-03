namespace StemSplitter.Engine.Onnx.Tests;

/// <summary>The rule a graphics card must pass before it separates: repeatable, finite and close to the CPU.</summary>
public class SelfCheckTests
{
    private static readonly string[] Sources = { "drums", "bass", "other", "vocals" };

    private static float[] Signal(int n, float scale = 1)
    {
        var x = new float[n];
        for (int i = 0; i < n; i++) x[i] = scale * MathF.Sin(i * 0.01f + i / 1000);
        return x;
    }

    [Fact]
    public void Identical_runs_close_to_the_reference_pass()
    {
        var reference = Signal(4000);
        var run = (float[])reference.Clone();
        for (int i = 0; i < run.Length; i++) run[i] *= 1 + 1e-5f; // about 100 dB
        var verdict = OnnxSelfCheck.Judge(reference, run, (float[])run.Clone(), Sources, 60);
        Assert.True(verdict.Passed);
        Assert.Null(verdict.Reason);
        Assert.InRange(verdict.WorstSnrDb, 90, 110);
    }

    [Fact]
    public void Wrong_results_fail_naming_the_worst_stem()
    {
        var reference = Signal(4000);
        var run = (float[])reference.Clone();
        for (int i = 3000; i < 4000; i++) run[i] *= 1.01f; // vocals about 40 dB off
        var verdict = OnnxSelfCheck.Judge(reference, run, (float[])run.Clone(), Sources, 60);
        Assert.False(verdict.Passed);
        Assert.InRange(verdict.WorstSnrDb, 39, 41);
        Assert.Equal("DirectML's results on this graphics card differ from the CPU's (40.0 dB on vocals, at least 60 dB needed), so the CPU separates instead.", verdict.Reason);
    }

    [Fact]
    public void The_fusion_bug_scale_of_error_fails()
    {
        // DirectML with graph fusion on: output around 1e5 where it should be around 1 (D12 spike, about -100 dB).
        var reference = Signal(4000);
        var run = Signal(4000, 1e5f);
        var verdict = OnnxSelfCheck.Judge(reference, run, (float[])run.Clone(), Sources, 60);
        Assert.False(verdict.Passed);
        Assert.True(verdict.WorstSnrDb < -90);
    }

    [Fact]
    public void Runs_that_differ_from_each_other_fail_even_when_both_are_close()
    {
        var reference = Signal(4000);
        var second = (float[])reference.Clone();
        second[1234] = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(second[1234]) + 1);
        var verdict = OnnxSelfCheck.Judge(reference, (float[])reference.Clone(), second, Sources, 60);
        Assert.False(verdict.Passed);
        Assert.Equal("DirectML gave different results for the same window twice on this graphics card, so the CPU separates instead.", verdict.Reason);
    }

    [Fact]
    public void Non_finite_output_fails()
    {
        var reference = Signal(4000);
        var run = (float[])reference.Clone();
        run[17] = float.NaN;
        var verdict = OnnxSelfCheck.Judge(reference, run, (float[])run.Clone(), Sources, 60);
        Assert.False(verdict.Passed);
        Assert.Contains("invalid numbers", verdict.Reason);
    }

    [Fact]
    public void The_check_window_is_deterministic_normalized_and_differs_per_channel()
    {
        const int seg = 343980;
        var a = OnnxSelfCheck.Window(seg);
        Assert.Equal(a, OnnxSelfCheck.Window(seg));
        Assert.Equal(2 * seg, a.Length);
        double mean = a.Average(v => (double)v);
        double std = Math.Sqrt(a.Sum(v => (v - mean) * (v - mean)) / (a.Length - 1));
        Assert.InRange(mean, -1e-6, 1e-6);
        Assert.InRange(std, 0.999, 1.001);
        Assert.False(a.AsSpan(0, seg).SequenceEqual(a.AsSpan(seg, seg)));
        Assert.All(a, v => Assert.True(float.IsFinite(v) && Math.Abs(v) < 10));
    }
}
