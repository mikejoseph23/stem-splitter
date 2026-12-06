using StemSplitter.Core.Tempo;

namespace StemSplitter.Core.Player;

/// <summary>Where the count-in's tempo comes from.</summary>
public enum TempoSource
{
    /// <summary>No tempo: no track, or no steady beat found (yet). A count-in play has a pre-roll instead of clicks.</summary>
    None,

    /// <summary>Detected from the track's separated drums.</summary>
    Detected,

    /// <summary>Tapped or typed for this track: overrides the detected tempo until it is cleared.</summary>
    Tapped,
}

/// <summary>
/// The count-in as the snapshot carries it: the settings, where the tempo comes from, and which beat is sounding. Null in
/// the snapshot in live mode.
/// </summary>
/// <param name="On">True when pressing play counts in first.</param>
/// <param name="Beats">How many clicks before the music (one bar is 4).</param>
/// <param name="Bpm">The tempo in effect: tapped, else detected, else the default (the song's tempo; the clicks follow the speed).</param>
/// <param name="FromLoopStart">True when, with a loop on and the playhead inside it, play starts from the loop's start.</param>
/// <param name="Beat">The beat sounding now, 1 to <paramref name="Beats"/>, or 0 when not counting in (moves without a change event, like the position).</param>
/// <param name="Source">Where <paramref name="Bpm"/> comes from; <see cref="TempoSource.None"/> means play has a pre-roll instead of clicks.</param>
/// <param name="DetectedBpm">The tempo detected from the drums (even one too unsure to use), or null when none yet.</param>
/// <param name="Confidence">How sure the detection is, 0 to 1 (it is used from <see cref="BeatGrid.Usable"/>).</param>
public sealed record PlayerCountIn(bool On, int Beats, double Bpm, bool FromLoopStart, int Beat,
    TempoSource Source = TempoSource.None, double? DetectedBpm = null, double Confidence = 0);

/// <summary>
/// How a count-in play starts. With clicks: the music starts at <see cref="Start"/> after <see cref="LeadFrames"/> frames
/// of <see cref="Beats"/> clicks <see cref="BeatFrames"/> apart, placed so the beat after the last click falls on the
/// song's beat. A pre-roll (no clicks, <see cref="LeadFrames"/> 0): the music starts a little early at
/// <see cref="Start"/> and counts you in itself.
/// </summary>
public readonly record struct CountInPlan(long Start, long BeatFrames, long LeadFrames, int Beats)
{
    /// <summary>True for a pre-roll: no clicks.</summary>
    public bool PreRoll => LeadFrames <= 0;
}

/// <summary>
/// The count-in rules. The clicks follow the song: a beat is the song's beat in source frames, and they are queued as
/// frames of the stem stream, which the engine takes at the speed (0.75 frames per output frame at 75 %), so at any speed
/// they keep time with the music as it is heard. The engine leaves the click channel out of its time stretch and the tick
/// is written compressed by the speed, so the tick itself sounds the same at every speed. Pure functions; the player
/// applies them.
/// </summary>
/// <remarks>
/// A count-in is <c>beats</c> clicks <c>beatFrames</c> apart, queued ahead of the music in the same stream, so the music
/// starts where the plan says to the sample, whatever the device's latency.
/// </remarks>
public static class CountInMath
{
    /// <summary>The slowest tempo (beats per minute).</summary>
    public const double MinBpm = 30;

    /// <summary>The fastest tempo (beats per minute).</summary>
    public const double MaxBpm = 300;

    /// <summary>The tempo used until one is set (beats per minute).</summary>
    public const double DefaultBpm = 120;

    /// <summary>The fewest clicks.</summary>
    public const int MinBeats = 1;

    /// <summary>The most clicks.</summary>
    public const int MaxBeats = 16;

    /// <summary>The clicks of one bar of 4/4.</summary>
    public const int DefaultBeats = 4;

    /// <summary>How long a tick sounds, in seconds (it decays well before this).</summary>
    public const double TickSeconds = 0.04;

    /// <summary>True for a tempo the count-in can use.</summary>
    public static bool IsValidBpm(double bpm) => double.IsFinite(bpm) && bpm >= MinBpm && bpm <= MaxBpm;

    /// <summary>Seconds of output time a pre-roll starts before the play point, when there is no tempo to click.</summary>
    public const double PreRollSeconds = 2.0;

    /// <summary>Stream (source) frames in one beat of the song at this tempo and rate, at least 1.</summary>
    public static long BeatFrames(double bpm, int sampleRate) =>
        Math.Max(1, (long)Math.Round(60.0 * sampleRate / bpm));

    /// <summary>Stream frames of a whole count-in that starts on a beat: <paramref name="beats"/> beats.</summary>
    public static long LeadFrames(int beats, double bpm, int sampleRate) => beats * BeatFrames(bpm, sampleRate);

    /// <summary>
    /// Plans a count-in play from <paramref name="pos"/>. The beat period is the tapped tempo, else the detected grid's
    /// local period. When the grid is sure of the beat near <paramref name="pos"/>, the clicks are placed so the beat after
    /// the last one is the song's next beat: the music comes in a fraction of a beat before it (a pickup), or, when the
    /// play point is just after a beat (by less than about 60 ms), from that beat, so its hit is not cut. Without a grid a
    /// tapped tempo clicks and the music follows the last click. With neither (no drums, rubato, a passage without a
    /// steady beat) the plan is a pre-roll: start <see cref="PreRollSeconds"/> of output time early, but not before
    /// <paramref name="earliest"/> (the start of the separated audio around <paramref name="pos"/>).
    /// </summary>
    public static CountInPlan Plan(long pos, int beats, double? tappedBpm, BeatGrid? grid, int sampleRate, double speed, long earliest)
    {
        if (!(speed > 0)) speed = 1;
        earliest = Math.Min(earliest, pos);
        double beat = 0, local = 0, sure = 0;
        bool onGrid = grid is { Bpm: > 0 } g && g.TryBeatNear(pos, 0.08 * sampleRate, out beat, out local, out sure) && sure >= BeatGrid.Usable;

        double period;
        if (tappedBpm is { } tapped && IsValidBpm(tapped)) period = 60.0 * sampleRate / tapped;
        else if (onGrid) period = local;
        else return new CountInPlan(Math.Max(earliest, pos - (long)Math.Round(PreRollSeconds * sampleRate * speed)), 0, 0, 0);

        long beatFrames = Math.Max(1, (long)Math.Round(period));
        long start = pos;
        double before = 0; // how far before the song's beat the music comes in
        if (onGrid)
        {
            double tolerance = Math.Min(0.25 * period, Math.Max(0.06 * sampleRate, 0.12 * period));
            double delta = ((beat - pos) % period + period) % period;
            if (delta > period - tolerance) start = Math.Max(earliest, pos - (long)Math.Round(period - delta)); // just after a beat: from it
            else before = delta;
        }
        long lead = beats * beatFrames - (long)Math.Round(before);
        return new CountInPlan(start, beatFrames, lead, beats);
    }

    /// <summary>
    /// The beat sounding after <paramref name="elapsed"/> frames of the count-in: 1 to <paramref name="beats"/>, or 0 once the
    /// count-in is over (the music has started). Before the first click (negative) it is 1.
    /// </summary>
    public static int BeatAt(long elapsed, long beatFrames, int beats)
    {
        if (beatFrames <= 0 || beats <= 0 || elapsed >= beatFrames * beats) return 0;
        if (elapsed < 0) return 1;
        return (int)Math.Min(beats, elapsed / beatFrames + 1);
    }

    /// <summary>
    /// One sample of the click track at stream frame <paramref name="frame"/> of the count-in: a short decaying sine at the
    /// start of every beat, higher and louder on the first. 0 between ticks. At a playback <paramref name="speed"/> other
    /// than 1 the tick is compressed by the speed, so that taken at the speed it sounds as it does at 1.
    /// </summary>
    public static float Click(long frame, long beatFrames, int sampleRate, double speed = 1)
    {
        if (frame < 0 || beatFrames <= 0 || !(speed > 0)) return 0;
        long inBeat = frame % beatFrames;
        double outFrames = inBeat / speed; // output frames since the tick began
        if (outFrames >= TickSeconds * sampleRate) return 0;
        bool accent = frame / beatFrames == 0;
        double t = outFrames / sampleRate;
        double attack = Math.Min(1.0, outFrames / (0.001 * sampleRate));   // 1 ms, so the tick starts without a pop
        double decay = Math.Exp(-t / 0.008);
        double freq = accent ? 1760 : 1175;
        double amplitude = accent ? 0.9 : 0.6;
        return (float)(amplitude * attack * decay * Math.Sin(2 * Math.PI * freq * t));
    }
}

/// <summary>
/// Tap tempo: the average of the intervals between the last few taps. Taps closer than a 300 bpm beat are bounces and are
/// ignored; a gap longer than <see cref="ResetAfter"/> starts a new count. A tap may carry where the song was heard when
/// it came (tapping along while it plays), which gives the beats' phase as well (<see cref="Anchor"/>). Thread-safe.
/// </summary>
public sealed class TapTempo
{
    /// <summary>A pause this long (two seconds is 30 bpm) means the next tap starts over.</summary>
    public static readonly TimeSpan ResetAfter = TimeSpan.FromSeconds(60.0 / CountInMath.MinBpm);

    /// <summary>The taps that are averaged; older ones fall away, so the tempo can follow a player who speeds up.</summary>
    public const int Window = 8;

    /// <summary>
    /// Seconds by which the song may move between two taps other than by the time between them (at the speed) and still
    /// count as one run: more means a seek or a loop wrap came between them.
    /// </summary>
    public const double MaxDriftSeconds = 0.1;

    private readonly object _gate = new();
    private readonly List<(DateTimeOffset At, double? Heard)> _taps = new();

    /// <summary>
    /// Registers a tap at <paramref name="now"/>, with the song's position heard then (seconds of the track) when it is
    /// playing. Returns the tempo and the taps counted so far; the tempo is null until there are two taps (or when the tap
    /// was ignored as a bounce).
    /// </summary>
    public (double? Bpm, int Taps) Tap(DateTimeOffset now, double? heardSeconds = null)
    {
        lock (_gate)
        {
            if (_taps.Count > 0)
            {
                var gap = now - _taps[^1].At;
                if (gap > ResetAfter) _taps.Clear();
                else if (gap < TimeSpan.FromSeconds(60.0 / CountInMath.MaxBpm)) return (Average(), _taps.Count);
            }
            _taps.Add((now, heardSeconds));
            if (_taps.Count > Window) _taps.RemoveAt(0);
            return (Average(), _taps.Count);
        }
    }

    /// <summary>
    /// Where a beat is (seconds of the track) from the taps so far that carried a position, for a song tempo of
    /// <paramref name="songBpm"/> heard at <paramref name="speed"/>; null without two such taps in a row.
    /// </summary>
    public double? Anchor(double songBpm, double speed)
    {
        lock (_gate) return AnchorOf(_taps, songBpm, speed);
    }

    /// <summary>Forgets the taps.</summary>
    public void Reset()
    {
        lock (_gate) _taps.Clear();
    }

    /// <summary>
    /// The phase of the taps: each heard position's distance from the last tap, less the whole beats in it, averaged and
    /// added to the last tap. Only the last run of taps whose positions moved with the clock counts (a seek or a loop wrap
    /// ends a run). Null without two taps in that run.
    /// </summary>
    public static double? AnchorOf(IReadOnlyList<(DateTimeOffset At, double? Heard)> taps, double songBpm, double speed)
    {
        if (!(songBpm > 0) || !(speed > 0) || taps.Count < 2 || taps[^1].Heard is not { } last) return null;
        int first = taps.Count - 1;
        while (first > 0 && taps[first - 1].Heard is { } before
            && Math.Abs(taps[first].Heard!.Value - before - (taps[first].At - taps[first - 1].At).TotalSeconds * speed) <= MaxDriftSeconds)
            first--;
        if (taps.Count - first < 2) return null;
        double period = 60.0 / songBpm;
        double sum = 0;
        for (int i = first; i < taps.Count; i++)
        {
            double d = taps[i].Heard!.Value - last;
            sum += d - Math.Round(d / period) * period;
        }
        return last + sum / (taps.Count - first);
    }

    private double? Average()
    {
        if (_taps.Count < 2) return null;
        double seconds = (_taps[^1].At - _taps[0].At).TotalSeconds / (_taps.Count - 1);
        double bpm = 60.0 / seconds;
        return Math.Round(Math.Clamp(bpm, CountInMath.MinBpm, CountInMath.MaxBpm), 1);
    }
}
