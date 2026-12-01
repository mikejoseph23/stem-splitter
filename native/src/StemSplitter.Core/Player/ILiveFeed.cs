namespace StemSplitter.Core.Player;

/// <summary>
/// What the player plays in live mode: a live session's separated stems on the session's own timeline, where sample 0
/// is the first captured sample. The live edge is the captured count less the session's fixed delay, so playing from it
/// releases every sample exactly that long after it was captured. Implemented by <c>StemSplitter.Core.Live.LiveSession</c>.
/// </summary>
/// <remarks>
/// Every member may be called from the player's feeder thread while the session's own threads run. <see cref="Read"/>
/// never blocks on inference: a sample that is not final yet reads as silence and is counted as late.
/// </remarks>
public interface ILiveFeed
{
    /// <summary>What is captured, by the name the user sees.</summary>
    string SourceName { get; }

    /// <summary>Stem names in model order.</summary>
    IReadOnlyList<string> Sources { get; }

    /// <summary>Samples per second of the stems (44100).</summary>
    int SampleRate { get; }

    /// <summary>The fixed delay D in samples.</summary>
    long DelaySamples { get; }

    /// <summary>True when the session writes its stems (rewind and replay work, and stopping keeps it as a library track).</summary>
    bool KeepingStems { get; }

    /// <summary>Samples captured so far, at <see cref="SampleRate"/>.</summary>
    long CapturedSamples { get; }

    /// <summary>The sample to play now to be exactly D behind the capture: <see cref="CapturedSamples"/> less D (negative in the first D seconds, which play as silence).</summary>
    long LiveEdge { get; }

    /// <summary>The oldest sample <see cref="Read"/> can still give back (0 when keeping stems).</summary>
    long OldestAvailable { get; }

    /// <summary>Windows whose samples were (partly) due before inference finished them; each was played as silence where late.</summary>
    long LateWindows { get; }

    /// <summary>
    /// Fills <paramref name="frames"/> interleaved stem frames (S × 2 floats each) from sample <paramref name="start"/>.
    /// Samples before 0, samples not separated yet and samples no longer kept read as silence. Returns how many of the
    /// frames were not separated yet (late).
    /// </summary>
    int Read(long start, Span<float> interleaved, int frames);

    /// <summary>
    /// The player's playhead (before output latency) while it follows the live edge, for clock-drift tracking.
    /// <paramref name="restarted"/> is true when playback (re)started at the live edge just now.
    /// </summary>
    void ObserveLivePlayhead(long playhead, bool restarted);
}
