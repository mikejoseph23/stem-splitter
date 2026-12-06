namespace StemSplitter.Core.Player;

/// <summary>What loop edges snap to: nothing, the nearest beat, or the nearest bar start of the beat grid.</summary>
public enum LoopSnap
{
    /// <summary>Not snapped: the edge stays where it was put.</summary>
    Off,

    /// <summary>The nearest beat.</summary>
    Beat,

    /// <summary>The nearest bar start.</summary>
    Bar,
}

/// <summary>The wire names of <see cref="LoopSnap"/> (<c>off</c>, <c>beat</c>, <c>bar</c>), for the setting and the commands.</summary>
public static class LoopSnapNames
{
    /// <summary>The names, the default (<c>beat</c>) first.</summary>
    public static IReadOnlyList<string> All { get; } = ["beat", "bar", "off"];

    /// <summary>The wire name of a mode.</summary>
    public static string Of(LoopSnap snap) => snap switch
    {
        LoopSnap.Off => "off",
        LoopSnap.Bar => "bar",
        _ => "beat",
    };

    /// <summary>Reads a wire name (case-insensitive); false when it is none of the three.</summary>
    public static bool TryParse(string? text, out LoopSnap snap)
    {
        switch (text?.Trim().ToLowerInvariant())
        {
            case "off": snap = LoopSnap.Off; return true;
            case "beat": snap = LoopSnap.Beat; return true;
            case "bar": snap = LoopSnap.Bar; return true;
            default: snap = LoopSnap.Beat; return false;
        }
    }
}

/// <summary>The A/B loop of the open track, as the snapshot carries it; null when no loop is set.</summary>
/// <param name="Start">Where the loop starts, in seconds.</param>
/// <param name="End">Where it ends, in seconds; playback that reaches it goes back to <paramref name="Start"/>.</param>
/// <param name="On">True while looping. A loop that is off stays set, so it can be turned on again.</param>
/// <param name="Snap">
/// What both edges sit on in the grid in effect now: bar starts, beats, or neither (<see cref="LoopSnap.Off"/>). Worked
/// out from the edges each time, so a correction of the grid changes it without moving the loop.
/// </param>
/// <param name="Bars">
/// The loop's length in whole bars when both edges are on the grid and it spans a whole number of bars (the app then
/// shows "4 bars"), else null.
/// </param>
public sealed record PlayerLoop(double Start, double End, bool On, LoopSnap Snap = LoopSnap.Off, int? Bars = null);

/// <summary>
/// The loop rules, in source samples so they hold whatever the playback rate. Pure functions; the player applies them.
/// </summary>
/// <remarks>
/// <para><b>When it wraps.</b> A run that starts at or before the loop's end plays up to the end and then goes back to the
/// start, again and again. A run that starts after the end (a seek past it) plays on to the end of the track with the
/// loop kept, so you can listen past it, or take a run-up from before the start, without setting the loop again.</para>
/// <para><b>Position.</b> Within one run the source position after <c>consumed</c> frames is
/// <see cref="SourceAt"/>: linear up to the end, then periodic over the loop.</para>
/// <para><b>Declick.</b> The last few frames before the end fade out and the first few after a wrap fade in
/// (<see cref="WrapGain"/>), so the jump never clicks. Nothing is dropped or added: the wrap is sample-accurate.</para>
/// </remarks>
public static class LoopMath
{
    /// <summary>
    /// Setting the loop's end this close behind the playhead (seconds) still counts as closing the loop there: the key press
    /// at the playhead arrives a moment after the playhead has moved on.
    /// </summary>
    public const double CloseGraceSeconds = 0.3;

    /// <summary>
    /// How far (samples) behind the playhead a newly set end still closes the loop there: <see cref="CloseGraceSeconds"/>,
    /// plus <paramref name="snapBack"/>, how far snapping moved the end back from where it was asked for (a snapped end
    /// can sit up to half a beat behind the key press).
    /// </summary>
    public static long CloseGrace(int sampleRate, long snapBack) => (long)Math.Round(CloseGraceSeconds * sampleRate) + Math.Max(0, snapBack);

    /// <summary>
    /// True when setting the end at <paramref name="end"/> with the playhead at <paramref name="position"/> closes the loop
    /// there (playback goes back to <paramref name="start"/>): the playhead is past the end by no more than
    /// <paramref name="grace"/>, and not before the start. An end ahead of the playhead is simply played on to.
    /// </summary>
    public static bool Closes(long position, long start, long end, long grace) =>
        position > end && position - end <= grace && position >= start;

    /// <summary>
    /// The source position after <paramref name="consumed"/> frames of a run that began at <paramref name="anchor"/>,
    /// wrapping over [<paramref name="start"/>, <paramref name="end"/>) when <paramref name="engaged"/>.
    /// </summary>
    public static long SourceAt(long anchor, long consumed, long start, long end, bool engaged)
    {
        if (consumed <= 0) return anchor;
        if (!engaged || end <= start) return anchor + consumed;
        long lead = end - anchor; // frames before the first wrap (zero when the run began at the end)
        if (consumed < lead) return anchor + consumed;
        return start + (consumed - lead) % (end - start);
    }

    /// <summary>
    /// How many times a run that began at <paramref name="anchor"/> has gone back to <paramref name="start"/> once
    /// <paramref name="consumed"/> of its frames have played (the same frames as <see cref="SourceAt"/>): none before the
    /// first wrap, then one more for every loop length. 0 when the run does not wrap.
    /// </summary>
    public static long WrapsHeard(long anchor, long consumed, long start, long end, bool engaged)
    {
        if (!engaged || end <= start || consumed <= 0 || anchor > end) return 0;
        long lead = end - anchor; // frames before the first wrap
        if (consumed < lead) return 0;
        return 1 + (consumed - lead) / (end - start);
    }

    /// <summary>True when a run starting at <paramref name="position"/> reaches the loop's end and wraps.</summary>
    public static bool Engages(long position, long end) => position <= end;

    /// <summary>
    /// The region a <c>loop.set</c> asks for. Given only a start, the end is kept when it is still far enough after it,
    /// otherwise the track's end; given only an end, the start is kept when it is far enough before it, otherwise 0. Both
    /// given in the wrong order are swapped. Null when the region would be shorter than <paramref name="minLength"/>.
    /// </summary>
    public static (long Start, long End)? Resolve(long? start, long? end, (long Start, long End)? current, long numSamples, long minLength)
    {
        if (start is null && end is null) return current;
        long s, e;
        if (start is { } a && end is { } b)
        {
            s = Math.Min(a, b);
            e = Math.Max(a, b);
        }
        else if (start is { } only)
        {
            s = only;
            e = current is { } c && c.End - only >= minLength ? c.End : numSamples;
        }
        else
        {
            e = end!.Value;
            s = current is { } c && e - c.Start >= minLength ? c.Start : 0;
        }
        s = Math.Clamp(s, 0, numSamples);
        e = Math.Clamp(e, 0, numSamples);
        return e - s >= Math.Max(1, minLength) ? (s, e) : null;
    }

    /// <summary>How many frames the declick fades over for a loop this long: <paramref name="fade"/>, at most a quarter of the loop.</summary>
    public static int FadeFrames(long start, long end, int fade) => (int)Math.Max(0, Math.Min(fade, (end - start) / 4));

    /// <summary>
    /// The declick gain of the frame at <paramref name="source"/>: fading out over the last <paramref name="fade"/> frames
    /// before <paramref name="end"/>, and, right after a wrap (<paramref name="afterWrap"/>), fading in over the first
    /// <paramref name="fade"/> frames from <paramref name="start"/>. 1 everywhere else. Never 0, so no frame is silent.
    /// </summary>
    public static float WrapGain(long source, long start, long end, int fade, bool afterWrap)
    {
        if (fade <= 0) return 1f;
        float g = 1f;
        if (source < end && source >= end - fade) g = (end - source) / (float)(fade + 1);
        if (afterWrap && source >= start && source < start + fade) g = Math.Min(g, (source - start + 1) / (float)(fade + 1));
        return g;
    }
}
