#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Hardware;

namespace StemSplitter.Core.Tests.Hardware;

public class TierTests
{
    [Theory]
    [InlineData(10, 3.0, HardwareTier.Gpu)]     // exactly at the limit: 3.33x and 3 s
    [InlineData(10, 1.0, HardwareTier.Gpu)]     // 10x
    [InlineData(10, 0.2, HardwareTier.Gpu)]
    [InlineData(10, 3.01, HardwareTier.Cpu)]    // just over 3 s (3.32x, but the chunk limit fails)
    [InlineData(10, 3.4, HardwareTier.Cpu)]     // the Mac Studio CPU figure is about 3.3x in the web docs
    [InlineData(10, 10.0, HardwareTier.Cpu)]    // 1x
    [InlineData(10, 60.0, HardwareTier.Cpu)]
    [InlineData(10, 0.0, HardwareTier.Cpu)]     // a broken timer never earns the fast tier
    [InlineData(5, 1.5, HardwareTier.Gpu)]      // a 5 s chunk is scaled to 10 s: 3 s
    [InlineData(5, 1.6, HardwareTier.Cpu)]
    public void Classification_follows_the_three_x_and_three_second_rule(double chunkSeconds, double warm, HardwareTier expected)
    {
        var m = new TierMeasurement(chunkSeconds, warm * 2, warm);
        Assert.Equal(expected, TierClassifier.Classify(m));
    }

    [Fact]
    public void Realtime_factor_is_chunk_over_warm_time()
    {
        Assert.Equal(5.0, new TierMeasurement(10, 4, 2).RealtimeFactor, 12);
    }

    [Fact]
    public void The_gpu_policy_allows_everything_with_no_reason()
    {
        var p = TierPolicy.From(Calibration(HardwareTier.Gpu, 12.5));
        Assert.True(p.PlayWhileSplitting);
        Assert.True(p.LiveCapture);
        Assert.Null(p.PlayWhileSplittingReason);
        Assert.Null(p.LiveCaptureReason);
    }

    [Fact]
    public void The_cpu_policy_refuses_both_with_a_sentence_that_names_the_speed()
    {
        var p = TierPolicy.From(Calibration(HardwareTier.Cpu, 1.4));
        Assert.False(p.PlayWhileSplitting);
        Assert.False(p.LiveCapture);
        Assert.Contains("1.4x", p.PlayWhileSplittingReason);
        Assert.Contains("1.4x", p.LiveCaptureReason);
        Assert.Contains("live capture", p.LiveCaptureReason);
    }

    [Fact]
    public void A_forced_tier_says_so_and_the_unmeasured_policy_offers_nothing()
    {
        var forced = TierPolicy.From(Calibration(HardwareTier.Cpu, 0) with { Source = TierCalibration.OverrideSource });
        Assert.Contains("STEM_TIER", forced.LiveCaptureReason);

        Assert.Null(TierPolicy.Unmeasured.Tier);
        Assert.False(TierPolicy.Unmeasured.PlayWhileSplitting);
        Assert.False(TierPolicy.Unmeasured.LiveCapture);
        Assert.Contains("not been measured", TierPolicy.Unmeasured.LiveCaptureReason);
    }

    internal static TierCalibration Calibration(HardwareTier tier, double factor) => new(
        tier, "python", "htdemucs", TestMachine.Studio, new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), 3, 10 / Math.Max(factor, 0.001), factor, 4);
}

internal static class TestMachine
{
    public static readonly MachineInfo Studio = new("Apple M3 Ultra", 32, 512L << 30, "Darwin 27.2.0", "macOS", "arm64");
    public static readonly MachineInfo Laptop = new("Apple M2", 8, 16L << 30, "Darwin 27.2.0", "macOS", "arm64");
}
