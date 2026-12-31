using System.Globalization;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Localization;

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
        CoreText.Get("Tier.Unmeasured"),
        CoreText.Get("Tier.Unmeasured"));

    /// <summary>There is no model to measure with: nothing is offered, and the reason says how to set it up.</summary>
    public static TierPolicy NoModel { get; } = new(
        null, false, false,
        EngineException.ModelNotSetUpSentence,
        EngineException.ModelNotSetUpSentence);

    /// <summary>Builds the policy for a calibration.</summary>
    public static TierPolicy From(TierCalibration calibration)
    {
        if (calibration.Tier == HardwareTier.Gpu)
            return new TierPolicy(HardwareTier.Gpu, true, true, null, null);

        bool forced = calibration.Source == TierCalibration.OverrideSource;
        return new TierPolicy(
            HardwareTier.Cpu,
            false,
            false,
            forced
                ? CoreText.Get("Tier.Forced.Split")
                : CoreText.Format("Tier.Measured.Split", calibration.RealtimeFactor, calibration.Model, calibration.Engine),
            forced
                ? CoreText.Format("Tier.Forced.Live", TierClassifier.MinRealtimeFactor, TierClassifier.MaxWarmChunkSeconds)
                : CoreText.Format("Tier.Measured.Live", calibration.RealtimeFactor, calibration.Model, calibration.Engine,
                    TierClassifier.MinRealtimeFactor, TierClassifier.MaxWarmChunkSeconds));
    }
}
