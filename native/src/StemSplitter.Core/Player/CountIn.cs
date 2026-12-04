namespace StemSplitter.Core.Player;

/// <summary>
/// The count-in as the snapshot carries it: the settings, and which beat is sounding. Null in the snapshot in live mode.
/// </summary>
/// <param name="On">True when pressing play counts in first.</param>
/// <param name="Beats">How many clicks before the music (one bar is 4).</param>
/// <param name="Bpm">The tempo of the open track (the default tempo when no track is open).</param>
/// <param name="FromLoopStart">True when, with a loop on and the playhead inside it, play starts from the loop's start.</param>
/// <param name="Beat">The beat sounding now, 1 to <paramref name="Beats"/>, or 0 when not counting in (moves without a change event, like the position).</param>
public sealed record PlayerCountIn(bool On, int Beats, double Bpm, bool FromLoopStart, int Beat);

/// <summary>
/// The count-in rules. The clicks are heard in output time: the tempo and the tick do not depend on the playback speed.
/// They are queued as frames of the stem stream, which the engine takes at the speed (0.75 frames per output frame at
/// 75 %), and the engine leaves the click channel out of its time stretch; so at a speed other than 1 a beat spans
/// <c>speed</c> times as many stream frames and the tick is written compressed by the same factor. Pure functions; the
/// player applies them.
/// </summary>
/// <remarks>
/// A count-in is <c>beats</c> beats of <c>beatFrames</c> stream frames each, queued ahead of the music in the same stream,
/// so the music starts on the beat after the last click, to the sample, whatever the device's latency.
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

    /// <summary>
    /// Stream frames in one beat at this tempo and rate, at least 1: a beat of output time, which at a playback
    /// <paramref name="speed"/> other than 1 spans <c>speed</c> times as many frames of the stream.
    /// </summary>
    public static long BeatFrames(double bpm, int sampleRate, double speed = 1) =>
        Math.Max(1, (long)Math.Round(60.0 * sampleRate * speed / bpm));

    /// <summary>Stream frames of the whole count-in: <paramref name="beats"/> beats.</summary>
    public static long LeadFrames(int beats, double bpm, int sampleRate, double speed = 1) => beats * BeatFrames(bpm, sampleRate, speed);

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
/// ignored; a gap longer than <see cref="ResetAfter"/> starts a new count. Thread-safe.
/// </summary>
public sealed class TapTempo
{
    /// <summary>A pause this long (two seconds is 30 bpm) means the next tap starts over.</summary>
    public static readonly TimeSpan ResetAfter = TimeSpan.FromSeconds(60.0 / CountInMath.MinBpm);

    /// <summary>The taps that are averaged; older ones fall away, so the tempo can follow a player who speeds up.</summary>
    public const int Window = 8;

    private readonly object _gate = new();
    private readonly List<DateTimeOffset> _taps = new();

    /// <summary>
    /// Registers a tap at <paramref name="now"/>. Returns the tempo and the taps counted so far; the tempo is null until
    /// there are two taps (or when the tap was ignored as a bounce).
    /// </summary>
    public (double? Bpm, int Taps) Tap(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_taps.Count > 0)
            {
                var gap = now - _taps[^1];
                if (gap > ResetAfter) _taps.Clear();
                else if (gap < TimeSpan.FromSeconds(60.0 / CountInMath.MaxBpm)) return (Average(), _taps.Count);
            }
            _taps.Add(now);
            if (_taps.Count > Window) _taps.RemoveAt(0);
            return (Average(), _taps.Count);
        }
    }

    /// <summary>Forgets the taps.</summary>
    public void Reset()
    {
        lock (_gate) _taps.Clear();
    }

    private double? Average()
    {
        if (_taps.Count < 2) return null;
        double seconds = (_taps[^1] - _taps[0]).TotalSeconds / (_taps.Count - 1);
        double bpm = 60.0 / seconds;
        return Math.Round(Math.Clamp(bpm, CountInMath.MinBpm, CountInMath.MaxBpm), 1);
    }
}
