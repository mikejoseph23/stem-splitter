using System.Text.Json;
using StemSplitter.Core.Dsp;
using StemSplitter.Core.Tests;

namespace StemSplitter.Engine.Native.Tests;

/// <summary>
/// The Accelerate spectral code in <c>libstemmodel</c> against the same HTDemucs golden vectors as the managed
/// <see cref="DemucsSpectral"/> (<c>native/golden/dsp/</c>), and against the managed code itself. Needs only the shim
/// (the fast lane builds it on a Mac); elsewhere these return early, because the native engine does not exist there.
/// </summary>
public class AccelerateSpectralTests
{
    private const double GoldenTolerance = 2e-6; // relative to the peak, as for the managed code
    private const double ManagedTolerance = 1e-6; // both compute in double; only the FFT's rounding differs

    private static bool Available => NativeWindowModelFactory.PlatformProblem() is null && CoreMLInterop.Probe() is null;

    public static TheoryData<string> Cases()
    {
        using var doc = GoldenFiles.Json("dsp", "spectral.json");
        var data = new TheoryData<string>();
        foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray()) data.Add(c.GetProperty("name").GetString()!);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Spec_and_ispec_match_htdemucs_and_the_managed_code(string name)
    {
        if (!Available) return;
        using var doc = GoldenFiles.Json("dsp", "spectral.json");
        var c = doc.RootElement.GetProperty("cases").EnumerateArray().Single(e => e.GetProperty("name").GetString() == name);
        int length = c.GetProperty("segment_samples").GetInt32();
        int sources = c.GetProperty("sources").GetInt32();
        var managed = new DemucsSpectral(length);
        using var native = new AccelerateSpectralPath(length);
        Assert.Equal(managed.SpecLength, native.SpecLength);

        if (c.TryGetProperty("mix", out var mixFile))
        {
            var mix = GoldenFiles.Floats("dsp", mixFile.GetString()!);
            var want = GoldenFiles.Floats("dsp", c.GetProperty("spec").GetString()!);
            var got = new float[native.SpecLength];
            native.Spec(mix, got);
            var reference = new float[managed.SpecLength];
            managed.Spec(mix, reference);
            AssertClose(want, got, GoldenTolerance, $"{name} spec vs htdemucs");
            AssertClose(reference, got, ManagedTolerance, $"{name} spec vs managed");
        }

        var input = GoldenFiles.Floats("dsp", c.GetProperty("ispec_input").GetString()!);
        var expected = GoldenFiles.Floats("dsp", c.GetProperty("ispec").GetString()!);
        var zeros = new float[sources * 2 * length];
        var wave = new float[zeros.Length];
        wave.AsSpan().Fill(float.NaN);
        native.ISpecAdd(input, sources, zeros, wave);
        AssertClose(expected, wave, GoldenTolerance, $"{name} ispec vs htdemucs");

        // With a time branch to add: the result is that branch plus the inverse.
        var time = new float[zeros.Length];
        for (int i = 0; i < time.Length; i++) time[i] = 0.001f * (i % 97);
        var sum = new float[zeros.Length];
        native.ISpecAdd(input, sources, time, sum);
        for (int i = 0; i < sum.Length; i++) Assert.Equal(time[i] + wave[i], sum[i]);
    }

    private static void AssertClose(float[] expected, float[] actual, double tolerance, string what)
    {
        Assert.Equal(expected.Length, actual.Length);
        double peak = expected.Max(v => Math.Abs((double)v)), worst = 0;
        for (int i = 0; i < expected.Length; i++)
        {
            double d = Math.Abs((double)expected[i] - actual[i]);
            if (!(d <= worst)) worst = d;
        }
        Assert.True(worst <= tolerance * peak, $"{what}: max abs difference {worst:E3} over {tolerance:E0} x peak {peak:E3}");
    }
}
