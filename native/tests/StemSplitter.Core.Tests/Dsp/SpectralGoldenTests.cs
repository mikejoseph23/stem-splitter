using System.Text.Json;
using StemSplitter.Core.Dsp;

namespace StemSplitter.Core.Tests.Dsp;

/// <summary>
/// <see cref="DemucsSpectral"/> against HTDemucs' own <c>_spec</c> and <c>_ispec</c> (torch, float32), from
/// <c>native/golden/dsp/</c> (<c>scripts/make_golden.py --spectral</c>). The C# side computes in double precision, so
/// the difference is torch's float32 rounding: a few 1e-7 relative.
/// </summary>
public class SpectralGoldenTests
{
    // Relative to the largest magnitude in the expected output.
    private const double Tolerance = 2e-6;

    public static TheoryData<string> Cases()
    {
        using var doc = GoldenFiles.Json("dsp", "spectral.json");
        var data = new TheoryData<string>();
        foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray()) data.Add(c.GetProperty("name").GetString()!);
        return data;
    }

    private static JsonElement Case(JsonDocument doc, string name) =>
        doc.RootElement.GetProperty("cases").EnumerateArray().Single(c => c.GetProperty("name").GetString() == name);

    [Theory]
    [MemberData(nameof(Cases))]
    public void Spec_matches_htdemucs(string name)
    {
        using var doc = GoldenFiles.Json("dsp", "spectral.json");
        var c = Case(doc, name);
        if (!c.TryGetProperty("mix", out var mixFile)) return; // an ispec-only case

        int length = c.GetProperty("segment_samples").GetInt32();
        var spectral = new DemucsSpectral(length);
        Assert.Equal(c.GetProperty("frames").GetInt32(), spectral.Frames);
        Assert.Equal(doc.RootElement.GetProperty("bins").GetInt32(), spectral.Bins);

        var mix = GoldenFiles.Floats("dsp", mixFile.GetString()!);
        var expected = GoldenFiles.Floats("dsp", c.GetProperty("spec").GetString()!);
        var actual = new float[spectral.SpecLength];
        spectral.Spec(mix, actual);

        AssertClose(expected, actual, $"{name} spec");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ISpec_matches_htdemucs(string name)
    {
        using var doc = GoldenFiles.Json("dsp", "spectral.json");
        var c = Case(doc, name);
        int length = c.GetProperty("segment_samples").GetInt32();
        int sources = c.GetProperty("sources").GetInt32();
        var spectral = new DemucsSpectral(length);

        var input = GoldenFiles.Floats("dsp", c.GetProperty("ispec_input").GetString()!);
        var expected = GoldenFiles.Floats("dsp", c.GetProperty("ispec").GetString()!);
        var actual = new float[sources * 2 * length];
        actual.AsSpan().Fill(float.NaN); // every sample must be written
        spectral.ISpec(input, sources, actual);

        AssertClose(expected, actual, $"{name} ispec");
    }

    [Fact]
    public void A_second_call_reuses_its_buffers_and_gives_the_same_result()
    {
        using var doc = GoldenFiles.Json("dsp", "spectral.json");
        var c = Case(doc, "noise");
        int length = c.GetProperty("segment_samples").GetInt32();
        var spectral = new DemucsSpectral(length);
        var input = GoldenFiles.Floats("dsp", c.GetProperty("ispec_input").GetString()!);
        var first = new float[2 * 2 * length];
        var second = new float[first.Length];
        spectral.ISpec(input, 2, first);
        spectral.ISpec(input, 2, second);
        Assert.Equal(first, second);
    }

    [Fact]
    public void The_production_window_has_the_contract_shape()
    {
        var spectral = new DemucsSpectral(343980);
        Assert.Equal(2048, spectral.Bins);
        Assert.Equal(336, spectral.Frames);
        Assert.Equal(1024, spectral.Hop);
        Assert.Equal(1536, spectral.Pad);
        Assert.Equal(4 * 2048 * 336, spectral.SpecLength);
    }

    [Fact]
    public void Wrong_lengths_and_a_too_short_window_are_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DemucsSpectral(4095));
        var spectral = new DemucsSpectral(9000);
        Assert.Throws<ArgumentException>(() => spectral.Spec(new float[17999], new float[spectral.SpecLength]));
        Assert.Throws<ArgumentException>(() => spectral.Spec(new float[18000], new float[spectral.SpecLength - 1]));
        Assert.Throws<ArgumentException>(() => spectral.ISpec(new float[spectral.SpecLength], 1, new float[17999]));
    }

    private static void AssertClose(float[] expected, float[] actual, string what)
    {
        Assert.Equal(expected.Length, actual.Length);
        double peak = 0, worst = 0;
        int at = -1;
        for (int i = 0; i < expected.Length; i++) peak = Math.Max(peak, Math.Abs(expected[i]));
        for (int i = 0; i < expected.Length; i++)
        {
            double d = Math.Abs((double)expected[i] - actual[i]);
            if (!(d <= worst)) { worst = d; at = i; } // NaN counts as the worst
        }
        Assert.True(worst <= Tolerance * peak,
            $"{what}: max abs difference {worst:E3} at {at} (expected {expected[Math.Max(at, 0)]}, got {actual[Math.Max(at, 0)]}), over {Tolerance:E0} x peak {peak:E3}");
    }
}
