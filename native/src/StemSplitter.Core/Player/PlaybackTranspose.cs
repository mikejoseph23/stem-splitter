namespace StemSplitter.Core.Player;

/// <summary>
/// The transpose rules: the range the player accepts and the steps. A transpose is whole semitones (−1 is a half step
/// down); the audio engine shifts the pitch of the mix after the stem faders on the same stretcher as the speed, so the
/// tempo does not change and the count-in's clicks are not transposed.
/// </summary>
public static class PlaybackTranspose
{
    /// <summary>Lowest transpose: six semitones down.</summary>
    public const int Min = -6;

    /// <summary>Highest transpose: six semitones up.</summary>
    public const int Max = 6;

    /// <summary>No transpose.</summary>
    public const int None = 0;

    /// <summary>True when <paramref name="semitones"/> is in range.</summary>
    public static bool IsAllowed(int semitones) => semitones is >= Min and <= Max;

    /// <summary>One semitone down, never below <see cref="Min"/>.</summary>
    public static int Down(int semitones) => Math.Clamp(semitones - 1, Min, Max);

    /// <summary>One semitone up, never above <see cref="Max"/>.</summary>
    public static int Up(int semitones) => Math.Clamp(semitones + 1, Min, Max);

    /// <summary>The readout: "+2", "−1" (a minus sign, not a hyphen), "0".</summary>
    public static string Format(int semitones) => semitones switch
    {
        > 0 => "+" + semitones.ToString(System.Globalization.CultureInfo.InvariantCulture),
        < 0 => "−" + (-semitones).ToString(System.Globalization.CultureInfo.InvariantCulture),
        _ => "0",
    };
}
