using StemSplitter.Core.Audio;

namespace StemSplitter.Core.Tests;

/// <summary>Normalization against the golden cases written by <c>normalize</c> in <c>engine.py</c>, plus its edge rules.</summary>
public class NormalizationTests
{
    private static AudioBuffer Stereo(float[] left, float[] right) => new(left.Concat(right).ToArray(), 2, left.Length);

    [Fact]
    public void Every_golden_case_matches()
    {
        using var doc = GoldenFiles.Json("engine", "normalization.json");
        int cases = 0;
        foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            string name = c.GetProperty("name").GetString()!;
            int n = c.GetProperty("num_samples").GetInt32();
            var wav = new AudioBuffer(GoldenFiles.Floats("engine", c.GetProperty("input").GetString()!), 2, n);

            var stats = Normalization.Measure(wav);
            Assert.True(RelativelyEqual(c.GetProperty("mean").GetDouble(), stats.Mean), $"{name}: mean {stats.Mean} vs {c.GetProperty("mean").GetDouble()}");
            Assert.True(RelativelyEqual(c.GetProperty("std").GetDouble(), stats.Std), $"{name}: std {stats.Std} vs {c.GetProperty("std").GetDouble()}");

            // Feed the normalization the golden statistics so a last-bit difference in the sums cannot hide a bug in
            // the float32 arithmetic, then check the sums on their own.
            var golden = new NormalizationStats(c.GetProperty("mean").GetDouble(), c.GetProperty("std").GetDouble());
            var normalized = Normalization.Normalize(wav, golden);
            AssertClose(GoldenFiles.Floats("engine", c.GetProperty("normalized").GetString()!), normalized.Data, name + " normalized");

            var restored = normalized.Data.ToArray();
            Normalization.Denormalize(restored, golden);
            AssertClose(GoldenFiles.Floats("engine", c.GetProperty("restored").GetString()!), restored, name + " restored");
            cases++;
        }
        Assert.True(cases >= 8);
    }

    [Fact]
    public void Silent_and_constant_tracks_get_std_one()
    {
        Assert.Equal(new NormalizationStats(0, 1), Normalization.Measure(new AudioBuffer(2, 100)));
        var dc = new AudioBuffer(2, 50);
        dc.Data.Fill(0.25f);
        var stats = Normalization.Measure(dc);
        Assert.Equal(0.25, stats.Mean);
        Assert.Equal(1.0, stats.Std);
    }

    [Fact]
    public void A_single_sample_has_no_spread()
    {
        var stats = Normalization.Measure(Stereo(new[] { 0.5f }, new[] { -0.25f }));
        Assert.Equal(0.125, stats.Mean);
        Assert.Equal(1.0, stats.Std);
    }

    [Fact]
    public void Std_is_unbiased_over_the_mono_mix()
    {
        // Mono mix is (0, 2) / 2 each... left 1,3 and right 1,3 give mono 1,3: mean 2, sample std sqrt(2).
        var stats = Normalization.Measure(Stereo(new[] { 1f, 3f }, new[] { 1f, 3f }));
        Assert.Equal(2.0, stats.Mean);
        Assert.Equal(Math.Sqrt(2), stats.Std, 12);
    }

    [Fact]
    public void A_non_finite_track_gets_std_one()
    {
        var stats = Normalization.Measure(Stereo(new[] { 1f, float.NaN, 3f }, new[] { 1f, 2f, 3f }));
        Assert.Equal(1.0, stats.Std);
    }

    [Fact]
    public void An_empty_track_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => Normalization.Measure(new AudioBuffer(2, 0)));
    }

    [Fact]
    public void Normalize_then_denormalize_restores_the_input()
    {
        var wav = new AudioBuffer(2, 5000);
        for (int i = 0; i < wav.Data.Length; i++) wav.Data[i] = MathF.Sin(i * 0.013f) * 0.7f + 0.1f;
        var stats = Normalization.Measure(wav);
        var back = Normalization.Normalize(wav, stats).Data.ToArray();
        Normalization.Denormalize(back, stats);
        for (int i = 0; i < back.Length; i++) Assert.True(Math.Abs(back[i] - wav.Data[i]) < 1e-5f);
    }

    private static bool RelativelyEqual(double expected, double actual) =>
        expected == actual || Math.Abs(expected - actual) <= 1e-12 * Math.Max(Math.Abs(expected), Math.Abs(actual));

    internal static void AssertClose(ReadOnlySpan<float> expected, ReadOnlySpan<float> actual, string label, float tolerance = 1e-6f)
    {
        Assert.True(expected.Length == actual.Length, $"{label}: length {actual.Length} vs {expected.Length}");
        float worst = 0;
        for (int i = 0; i < expected.Length; i++) worst = Math.Max(worst, Math.Abs(expected[i] - actual[i]));
        Assert.True(worst <= tolerance, $"{label}: max abs difference {worst}");
    }
}
