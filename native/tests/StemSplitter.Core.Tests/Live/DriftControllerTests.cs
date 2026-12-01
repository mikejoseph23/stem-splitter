using StemSplitter.Core.Live;

namespace StemSplitter.Core.Tests.Live;

/// <summary>
/// The drift controller over a simulated hour: a capture clock that runs fast or slow against the output, observed every
/// 10 ms as the player's feeder does. The fill level (captured less played) must stay within the threshold plus a
/// little overshoot, with few corrections.
/// </summary>
public class DriftControllerTests(ITestOutputHelper output)
{
    private const int Rate = 44100;

    /// <summary>Simulates <paramref name="seconds"/> of output; returns the worst distance of the raw fill level from its settled value.</summary>
    private static (double WorstSeconds, DriftController Controller) Simulate(double driftPpm, double seconds, double jitterSeconds = 0)
    {
        var controller = new DriftController(Rate);
        var random = new Random(5);
        const int step = Rate / 100;
        const long delay = 8 * Rate;
        double captured = delay; // the queue holds the delay when playback starts at the live edge
        long playhead = 0;
        controller.Restart(playhead);
        double worst = 0;
        double settled = double.NaN;
        for (long t = 0; t < seconds * 100; t++)
        {
            playhead += step;
            captured += step * (1 + driftPpm * 1e-6) * controller.Adjust;
            long seen = (long)captured - (long)(random.NextDouble() * jitterSeconds * Rate); // the pump reads late
            controller.Observe(seen, playhead);
            if (double.IsNaN(settled) && !double.IsNaN(controller.Baseline)) settled = controller.Baseline;
            if (!double.IsNaN(settled)) worst = Math.Max(worst, Math.Abs(captured - playhead - settled) / Rate);
        }
        return (worst, controller);
    }

    [Theory]
    [InlineData(100.0)]
    [InlineData(-100.0)]
    [InlineData(500.0)]
    [InlineData(-1000.0)]
    public void Keeps_the_fill_level_bounded_over_a_simulated_hour(double ppm)
    {
        var (worst, controller) = Simulate(ppm, 3600, jitterSeconds: 0.01);
        output.WriteLine($"{ppm:+0;-0} ppm: worst fill error {worst * 1000:0} ms, {controller.Corrections} corrections, final adjust {(controller.Adjust - 1) * 1e6:+0.0;-0.0} ppm");
        Assert.True(worst < 0.15, $"the fill level wandered {worst * 1000:0} ms");
        Assert.InRange(controller.Corrections, 1, 6);
        // What it learned cancels the drift to within a few ppm.
        Assert.InRange((controller.Adjust - 1) * 1e6, -ppm - 10, -ppm + 10);
    }

    [Fact]
    public void Without_drift_nothing_is_corrected()
    {
        var (worst, controller) = Simulate(0, 3600, jitterSeconds: 0.02);
        Assert.Equal(0, controller.Corrections);
        Assert.Equal(1.0, controller.Adjust);
        Assert.True(worst < 0.03);
    }

    [Fact]
    public void A_restart_settles_again_and_keeps_what_was_learned()
    {
        var (_, controller) = Simulate(300, 1200);
        Assert.True(controller.Corrections > 0);
        controller.Restart(0);
        Assert.True(double.IsNaN(controller.Baseline));
        Assert.InRange((controller.Adjust - 1) * 1e6, -310, -290); // the learned drift, without a catch-up push
    }
}
