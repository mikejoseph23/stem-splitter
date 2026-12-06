using StemSplitter.Core.Tempo;

namespace StemSplitter.Core.Player;

/// <summary>Which separated audio the detected grid was found in, as the snapshot names it.</summary>
public enum TempoOrigin
{
    /// <summary>The drums stem.</summary>
    Drums,

    /// <summary>The other instruments (the mix without drums and vocals), where the drums are missing or too weak.</summary>
    Others,
}

/// <summary>The user's half or double correction of the tempo, as the snapshot names it (<c>"half"</c>, <c>"normal"</c>, <c>"double"</c>).</summary>
public enum TempoFactor
{
    /// <summary>Every other beat: the tempo halved (the detection found twice the song's tempo).</summary>
    Half,

    /// <summary>As detected, or as tapped or typed.</summary>
    Normal,

    /// <summary>A beat midway between each pair: the tempo doubled.</summary>
    Double,
}

/// <summary>
/// The tempo and beat grid as the snapshot carries them; null in live mode and with no track. The beat positions are
/// not here (thousands of numbers): <c>tempo.grid</c> returns them, and <see cref="Revision"/> says when to ask again.
/// </summary>
/// <param name="Bpm">The tempo in effect (after half or double), or null when there is none.</param>
/// <param name="Source">Detected, tapped (any correction by the user), or none.</param>
/// <param name="DetectedFrom">Where the detected grid came from, or null when nothing usable was detected.</param>
/// <param name="Confidence">How sure the detection is, 0 to 1.</param>
/// <param name="BeatsPerBar">Beats in a bar.</param>
/// <param name="BarStart">Where bar 1 starts, in seconds: the bar start the user set, else the grid's first bar; null with no beats.</param>
/// <param name="NudgeMs">How far the grid is moved, in milliseconds (negative: earlier).</param>
/// <param name="Revision">Changes whenever the beats, bars or trusted stretches change.</param>
/// <param name="Factor">The track's half or double correction (<see cref="TrackTempo.Factor"/>); a typed or tapped tempo resets it to normal. Added in 2.1.0 (B9).</param>
public sealed record PlayerTempo(double? Bpm, TempoSource Source, TempoOrigin? DetectedFrom, double Confidence, int BeatsPerBar,
    double? BarStart, double NudgeMs, long Revision, TempoFactor Factor = TempoFactor.Normal)
{
    /// <summary>The factor of a <see cref="TrackTempo"/> (0.5, 1 or 2) as the snapshot names it.</summary>
    public static TempoFactor FactorOf(double factor) => factor switch { 0.5 => TempoFactor.Half, 2 => TempoFactor.Double, _ => TempoFactor.Normal };
}

/// <summary>
/// One change to the open track's tempo correction (<see cref="IPlayer.SetTempo"/>); every field may be left out, and
/// what is given is applied in the order of the fields.
/// </summary>
public sealed record TempoChange
{
    /// <summary>A manual tempo (30 to 300 bpm, the song's tempo). It resets the factor to normal and gets a phase (see <see cref="AnchorSeconds"/>).</summary>
    public double? Bpm { get; init; }

    /// <summary>
    /// Where one beat of the manual tempo was heard (seconds of the track; from taps along with the music). A trusted
    /// detected beat close to it is used instead. Without it the tempo keeps the anchor it had, else anchors to the
    /// detected beat nearest the playhead, else to the playhead.
    /// </summary>
    public double? AnchorSeconds { get; init; }

    /// <summary>0.5 (half), 1 (normal) or 2 (double).</summary>
    public double? Factor { get; init; }

    /// <summary>Moves the grid this many milliseconds later (negative: earlier); limited to half a beat. 0 for none.</summary>
    public double? NudgeMs { get; init; }

    /// <summary>A bar starts on the beat nearest this point, in seconds.</summary>
    public double? BarStartSeconds { get; init; }

    /// <summary>A bar starts on the beat nearest the playhead.</summary>
    public bool BarStartHere { get; init; }

    /// <summary>Beats in a bar (<see cref="TrackTempo.MinBeatsPerBar"/> to <see cref="TrackTempo.MaxBeatsPerBar"/>).</summary>
    public int? BeatsPerBar { get; init; }

    /// <summary>True when nothing is given.</summary>
    public bool IsEmpty => Bpm is null && Factor is null && NudgeMs is null && BarStartSeconds is null && !BarStartHere && BeatsPerBar is null;
}

/// <summary>The open track's tempo block and the grid in effect behind it (<see cref="IPlayer.ReadTempoGrid"/>).</summary>
public sealed record PlayerTempoGrid(PlayerTempo Tempo, TempoGrid Grid);
