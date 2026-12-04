using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Player;

/// <summary>
/// The speed rules: the range and the step the player accepts, and where the playhead is at a speed other than 1. Speeds
/// are ratios (0.75 is 75 %); the audio engine stretches the mix after the stem faders, so the pitch does not change.
/// </summary>
public static class PlaybackSpeed
{
    /// <summary>Slowest speed: half speed.</summary>
    public const double Min = 0.5;

    /// <summary>Fastest speed.</summary>
    public const double Max = 1.25;

    /// <summary>The step between speeds (5 %).</summary>
    public const double Step = 0.05;

    /// <summary>Normal speed.</summary>
    public const double Normal = 1.0;

    /// <summary>The nearest allowed speed: clamped to <see cref="Min"/>..<see cref="Max"/> and rounded to a whole step.</summary>
    public static double Snap(double speed)
    {
        if (!double.IsFinite(speed)) return Normal;
        double clamped = Math.Clamp(speed, Min, Max);
        return Math.Round(Math.Round(clamped / Step) * Step, 2);
    }

    /// <summary>A speed as a whole percentage (0.75 is 75).</summary>
    public static int ToPercent(double speed) => (int)Math.Round(speed * 100);

    /// <summary>One step slower, never below <see cref="Min"/>.</summary>
    public static double Slower(double speed) => Snap(Snap(speed) - Step);

    /// <summary>One step faster, never above <see cref="Max"/>.</summary>
    public static double Faster(double speed) => Snap(Snap(speed) + Step);

    /// <summary>True when <paramref name="speed"/> is in range and on a step.</summary>
    public static bool IsAllowed(double speed) => double.IsFinite(speed) && Math.Abs(Snap(speed) - speed) < 1e-9;

    /// <summary>
    /// The source sample being heard: the run's anchor plus the frames the engine has taken, less what its stretcher still
    /// holds and less the device's latency, which is in seconds of output and so covers <c>Speed</c> times as many source
    /// frames. Not clamped.
    /// </summary>
    public static long Heard(long anchor, PlaybackClock clock, int sampleRate)
    {
        double speed = clock.Speed > 0 ? clock.Speed : 1.0; // default(PlaybackClock) has 0
        double behind = clock.HeldFrames + clock.OutputLatencySeconds * sampleRate * speed;
        return anchor + clock.FramesPlayed - (long)Math.Round(behind);
    }
}
