using StemSplitter.Core.Hardware;

namespace StemSplitter.Core.Player;

/// <summary>Where the player learns what the machine's tier allows.</summary>
public interface ITierPolicySource
{
    /// <summary>The current policy. <see cref="TierPolicy.Unmeasured"/> until the machine has been measured.</summary>
    TierPolicy Current { get; }

    /// <summary>Raised when <see cref="Current"/> changes.</summary>
    event Action<TierPolicy>? Changed;
}

/// <summary>
/// A tier policy that the host sets once calibration has run (or a test sets directly). Until then the policy is
/// <see cref="TierPolicy.Unmeasured"/>, which does not allow playing while splitting.
/// </summary>
public sealed class TierPolicyHolder : ITierPolicySource
{
    private TierPolicy _current;

    /// <summary>Starts with <paramref name="initial"/> (default: unmeasured).</summary>
    public TierPolicyHolder(TierPolicy? initial = null) => _current = initial ?? TierPolicy.Unmeasured;

    /// <inheritdoc />
    public TierPolicy Current => Volatile.Read(ref _current);

    /// <inheritdoc />
    public event Action<TierPolicy>? Changed;

    /// <summary>Replaces the policy and tells listeners.</summary>
    public void Set(TierPolicy policy)
    {
        Volatile.Write(ref _current, policy);
        Changed?.Invoke(policy);
    }

    /// <summary>The policy of a GPU-tier machine: play while splitting, live capture offered.</summary>
    public static TierPolicy Gpu { get; } = new(HardwareTier.Gpu, true, true, null, null);
}

/// <summary>Tuning for <see cref="StemPlayer"/>.</summary>
public sealed record PlayerOptions
{
    /// <summary>How much audio the feeder keeps queued in the audio engine. About one second is enough; more only delays a seek.</summary>
    public double TargetQueuedSeconds { get; init; } = 1.0;

    /// <summary>How often the feeder thread tops the queue up.</summary>
    public TimeSpan FeederInterval { get; init; } = TimeSpan.FromMilliseconds(15);

    /// <summary>
    /// True (the default) starts a feeder thread. Tests switch it off and call <see cref="StemPlayer.Pump"/> themselves
    /// after moving the manual clock, so nothing depends on real time.
    /// </summary>
    public bool RunFeeder { get; init; } = true;

    /// <summary>Play within this many seconds of the end restarts from the top (as the web version).</summary>
    public double RestartThresholdSeconds { get; init; } = 0.05;

    /// <summary>
    /// How much audio the feeder keeps queued in live mode. Less than in file mode, because a live sample must be
    /// separated before it is queued: the queue comes out of the live delay's fixed half-second margin.
    /// </summary>
    public double LiveQueuedSeconds { get; init; } = 0.25;

    /// <summary>Frames copied to the engine per call; the feeder's reusable block.</summary>
    public int BlockFrames { get; init; } = 2048;

    /// <summary>The shortest A/B loop, in seconds.</summary>
    public double MinLoopSeconds { get; init; } = 0.1;

    /// <summary>
    /// Frames the loop wrap fades out over before the loop's end and in over after its start (about 5 ms), so the jump
    /// never clicks. Zero turns the declick off (tests that compare samples exactly).
    /// </summary>
    public int LoopFadeFrames { get; init; } = 220;
}
