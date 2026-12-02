using StemSplitter.Core.Engine;
using StemSplitter.Core.Hardware;

namespace StemSplitter.Core.Live;

/// <summary>Where a live session's delay came from, for the log and the summary a user can read.</summary>
/// <param name="Seconds">The delay D: window length plus budget.</param>
/// <param name="Samples">D in samples at the model's rate.</param>
/// <param name="WindowSeconds">The model window's length.</param>
/// <param name="WindowP99Seconds">The window inference time the budget was built on.</param>
/// <param name="BudgetSeconds">Twice that, plus the fixed margin.</param>
/// <param name="Basis">
/// How the window time was found: <c>calibration</c> (the p99 the tier calibration stored), <c>calibration-mean</c> (an
/// older calibration without one: its warm chunk time over its window count), <c>measured</c> or <c>assumed</c>.
/// </param>
public sealed record LiveDelayInfo(double Seconds, long Samples, double WindowSeconds, double WindowP99Seconds, double BudgetSeconds, string Basis);

/// <summary>
/// The live delay D, fixed when a session starts: the model window (a sample is final only when the last window covering
/// it has run, and the first sample of a block waits a whole window) plus a compute budget of twice the p99 window time
/// plus half a second. There is no user setting.
/// </summary>
public static class LiveDelay
{
    /// <summary>The fixed part of the budget: capture buffering, the pump, the output queue.</summary>
    public const double MarginSeconds = 0.5;

    /// <summary>The window time assumed when the tier was forced (<c>STEM_TIER</c>) and nothing was measured.</summary>
    public const double AssumedWindowSeconds = 0.5;

    /// <summary>D for a window of <paramref name="segmentSamples"/> at <paramref name="sampleRate"/> and a p99 window time.</summary>
    public static LiveDelayInfo Compute(int segmentSamples, int sampleRate, double windowP99Seconds, string basis = "measured")
    {
        if (segmentSamples <= 0) throw new ArgumentOutOfRangeException(nameof(segmentSamples));
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (!(windowP99Seconds >= 0)) throw new ArgumentOutOfRangeException(nameof(windowP99Seconds));
        double window = (double)segmentSamples / sampleRate;
        double budget = 2 * windowP99Seconds + MarginSeconds;
        double seconds = window + budget;
        return new LiveDelayInfo(seconds, (long)Math.Ceiling(seconds * sampleRate), window, windowP99Seconds, budget, basis);
    }

    /// <summary>
    /// D from the tier calibration, built on the window p99 it stored (<see cref="TierCalibration.WindowP99Seconds"/>). A
    /// calibration saved before that field existed has none: the warm 10 second chunk time over its window count stands in
    /// for it (a mean, which agreed with the measured p99 on the Mac Studio but is an estimate). A forced tier has no
    /// timings: <see cref="AssumedWindowSeconds"/> is used.
    /// </summary>
    public static LiveDelayInfo FromCalibration(TierCalibration? calibration, ModelDescriptor model)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (calibration is null || calibration.Source != TierCalibration.MeasuredSource || !(calibration.WarmChunkSeconds > 0))
            return Compute(model.SegmentSamples, model.SampleRate, AssumedWindowSeconds, "assumed");
        if (calibration.WindowP99Seconds > 0)
            return Compute(model.SegmentSamples, model.SampleRate, calibration.WindowP99Seconds, "calibration");
        int chunk = (int)Math.Round(TierClassifier.ChunkSeconds * model.SampleRate);
        int windows = WindowGrid.WindowsForRange(chunk, 0, chunk, model.SegmentSamples).Count;
        return Compute(model.SegmentSamples, model.SampleRate, calibration.WarmChunkSeconds / windows, "calibration-mean");
    }
}
