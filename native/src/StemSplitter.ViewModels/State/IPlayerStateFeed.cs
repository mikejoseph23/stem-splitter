namespace StemSplitter.ViewModels.State;

/// <summary>
/// The player's state as the UI sees it: the latest snapshot, a change event, and a level reader cheap enough to poll
/// every frame. M10 provides the real one (in-process or over the control channel's <c>subscribe</c>); the
/// <see cref="Mock.MockSession"/> provides one for <c>--mock</c> and the tests.
/// </summary>
public interface IPlayerStateFeed
{
    /// <summary>The latest snapshot. Reading it never blocks. <see cref="PlayerSnapshot.Position"/> moves while playing.</summary>
    PlayerSnapshot Current { get; }

    /// <summary>Raised on any thread when anything but the position changes.</summary>
    event Action<PlayerSnapshot>? Changed;

    /// <summary>
    /// Raised on any thread for every song being split, the open one or not, after the <see cref="Changed"/> the same
    /// event caused. A feed without a splitter never raises it.
    /// </summary>
    event Action<SplitNews>? SplitChanged { add { } remove { } }

    /// <summary>
    /// Reads the latest peak levels (linear, 0 to 1 and above for overs): one per stem in snapshot order,
    /// post-fader and pre-master; the monitor input; the master output. Polled at frame rate.
    /// </summary>
    void ReadLevels(Span<float> stemPeaks, out float monitorPeak, out float masterPeak);
}
