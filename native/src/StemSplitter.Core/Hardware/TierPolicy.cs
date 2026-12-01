using System.Globalization;

namespace StemSplitter.Core.Hardware;

/// <summary>
/// What the machine's tier allows, for the player and the live pipeline to consume. A refused feature carries the
/// sentence to show the user.
/// </summary>
/// <param name="Tier">The tier, or null when the machine has not been measured yet.</param>
/// <param name="PlayWhileSplitting">True when playback can start while separation is still running.</param>
/// <param name="LiveCapture">True when live capture is offered.</param>
/// <param name="PlayWhileSplittingReason">Why not, when <paramref name="PlayWhileSplitting"/> is false; otherwise null.</param>
/// <param name="LiveCaptureReason">Why not, when <paramref name="LiveCapture"/> is false; otherwise null.</param>
public sealed record TierPolicy(
    HardwareTier? Tier,
    bool PlayWhileSplitting,
    bool LiveCapture,
    string? PlayWhileSplittingReason,
    string? LiveCaptureReason)
{
    /// <summary>The policy before any calibration: nothing is offered until the machine has been measured.</summary>
    public static TierPolicy Unmeasured { get; } = new(
        null, false, false,
        "This machine has not been measured yet.",
        "This machine has not been measured yet.");

    /// <summary>Builds the policy for a calibration.</summary>
    public static TierPolicy From(TierCalibration calibration)
    {
        if (calibration.Tier == HardwareTier.Gpu)
            return new TierPolicy(HardwareTier.Gpu, true, true, null, null);

        string forced = calibration.Source == TierCalibration.OverrideSource ? " (set by STEM_TIER)" : "";
        string speed = calibration.Source == TierCalibration.OverrideSource
            ? "The speed tier was forced to cpu"
            : $"This machine separates at {calibration.RealtimeFactor.ToString("0.0", CultureInfo.InvariantCulture)}x realtime with {calibration.Model} on {calibration.Engine}";
        return new TierPolicy(
            HardwareTier.Cpu,
            false,
            false,
            $"{speed}{forced}, so a track is split first and played when it is done.",
            $"{speed}{forced}; live capture needs at least {TierClassifier.MinRealtimeFactor:0}x realtime and a 10 second chunk in {TierClassifier.MaxWarmChunkSeconds:0} seconds or less.");
    }
}
