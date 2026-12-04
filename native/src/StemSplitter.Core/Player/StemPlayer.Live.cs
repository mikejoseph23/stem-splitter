using Microsoft.Extensions.Logging;
using StemSplitter.Core.Mixer;
using StemSplitter.Core.Localization;

namespace StemSplitter.Core.Player;

public sealed partial class StemPlayer
{
    // Live mode plays an ILiveFeed instead of a library track. Everything after the feed is the file player's: the same
    // audio engine, the same mixer state and gains, the same meters and the same transport calls. The playhead is on the
    // session's timeline (sample 0 is the first captured sample). Following the live edge, frame j of a run plays sample
    // anchor + j with anchor = the feed's live edge when the run began, so every sample sounds D after its capture.
    // With kept stems, Pause and Seek work inside the session; Seek to the live edge (or GoLive) follows it again.

    /// <summary>Sentence for a rewind without kept stems.</summary>
    public static string RewindNeedsKeptStems => CoreText.Get("Live.RewindNeedsKeptStems");

    private volatile ILiveFeed? _liveFeed;
    private volatile LiveNote? _liveNote;
    private bool _liveAtEdge;
    private bool _priming;          // the device was started on silence; the edge is read once it plays

    /// <summary>The latest capture event, as the snapshot shows it.</summary>
    private sealed record LiveNote(string Message, Platform.CaptureEventKind Kind);

    private int LiveTargetFrames => Math.Max(1, (int)(_options.LiveQueuedSeconds * _sampleRate));

    /// <summary>The live feed being played, or null in file mode.</summary>
    public ILiveFeed? LiveFeed => _liveFeed;

    /// <summary>
    /// Switches to live mode on <paramref name="feed"/>: stops and closes the file track, restores the mixer by stem name,
    /// and starts playing at the live edge. The snapshot's mode becomes <see cref="PlayerMode.Live"/>.
    /// </summary>
    /// <exception cref="PlayerRefusedException">The audio device cannot play; the player stays in live mode, paused.</exception>
    public void EnterLive(ILiveFeed feed)
    {
        ArgumentNullException.ThrowIfNull(feed);
        (PlayerSnapshot, long) published;
        PlayerRefusedException? refused = null;
        lock (_gate)
        {
            ThrowIfDisposed();
            ++_epoch; // a file load still in flight is dropped
            StopRunLocked();
            ClearTrackLocked();
            _opening = false;
            _failure = null;
            _liveFeed = feed;
            _liveNote = null;
            _sources = feed.Sources.ToArray();
            _sampleRate = feed.SampleRate;
            _numSamples = long.MaxValue;
            var mix = MixerLogic.RestoreMix(_savedMixer, _sources);
            _stems = mix.Stems.ToArray();
            _masterDb = mix.MasterDb;
            int width = _sources.Length * 2;
            if (_block.Length < width * _options.BlockFrames) _block = new float[width * _options.BlockFrames];
            _liveAtEdge = true;
            _rest = Rest.Paused;
            _wantPlay = true;
            _speed = PlaybackSpeed.Normal; // live audio cannot be slowed down: it has to keep up with what arrives
            ApplySpeedLocked();
            _transpose = PlaybackTranspose.None; // nor transposed, like the speed
            ApplyTransposeLocked();
            try { BeginLiveRunLocked(feed.LiveEdge); }
            catch (PlayerRefusedException ex)
            {
                _wantPlay = false;
                _live = null;
                refused = ex;
            }
            if (_engineOpen && _openStems == EngineStems) ApplyGainsLocked();
            published = PublishLocked();
        }
        Raise(published);
        Wake();
        if (refused is not null) throw new PlayerRefusedException(refused.Message, refused);
    }

    /// <summary>Leaves live mode: stops the output and returns to an empty file player. Does nothing in file mode.</summary>
    public void ExitLive()
    {
        (PlayerSnapshot, long) published;
        lock (_gate)
        {
            if (_disposed || _liveFeed is null) return;
            StopRunLocked();
            _liveFeed = null;
            _liveNote = null;
            _failure = null; // a failed session's message goes with the session
            _liveAtEdge = false;
            ClearTrackLocked();
            published = PublishLocked();
        }
        Raise(published);
    }

    /// <summary>
    /// The live session stopped working (separation failed): pause, and show the sentence as the player's error until
    /// the session is stopped. Does nothing in file mode.
    /// </summary>
    public void FailLive(string message)
    {
        (PlayerSnapshot, long) published;
        lock (_gate)
        {
            if (_disposed || _liveFeed is null) return;
            StopRunLocked();
            _wantPlay = false;
            _rest = Rest.Paused;
            _failure = string.IsNullOrWhiteSpace(message) ? CoreText.Get("Live.CaptureStopped") : message;
            published = PublishLocked();
        }
        Raise(published);
    }

    /// <summary>
    /// Shows what the capture reported (device or format change, the source quit, only silence arriving) in the live
    /// block of the snapshot, until the next event or the end of the session. Does nothing in file mode.
    /// </summary>
    public void ReportLiveEvent(Platform.CaptureEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        (PlayerSnapshot, long) published;
        lock (_gate)
        {
            if (_disposed || _liveFeed is null) return;
            _liveNote = new LiveNote(e.Message ?? DefaultNotice(e.Kind), e.Kind);
            published = PublishLocked();
        }
        Raise(published);
    }

    private static string DefaultNotice(Platform.CaptureEventKind kind) => kind switch
    {
        Platform.CaptureEventKind.FormatChanged => CoreText.Get("Live.Notice.FormatChanged"),
        Platform.CaptureEventKind.DeviceChanged => CoreText.Get("Live.Notice.DeviceChanged"),
        Platform.CaptureEventKind.SourceQuit => CoreText.Get("Live.Notice.SourceQuit"),
        Platform.CaptureEventKind.SilenceSuspected => CoreText.Get("Live.Notice.Silence"),
        _ => CoreText.Get("Live.Notice.Other"),
    };

    /// <summary>Jumps to the live edge and plays (live mode only).</summary>
    /// <exception cref="PlayerRefusedException">Not in live mode, or the device cannot play.</exception>
    public void GoLive()
    {
        (PlayerSnapshot, long) published;
        PlayerRefusedException? refused = null;
        lock (_gate)
        {
            ThrowIfDisposed();
            var feed = _liveFeed ?? throw new PlayerRefusedException(CoreText.Get("Live.NotRunning"));
            if (_deviceError is not null) throw new PlayerRefusedException(_deviceError);
            _liveAtEdge = true;
            _wantPlay = true;
            _rest = Rest.Paused;
            try { BeginLiveRunLocked(feed.LiveEdge); }
            catch (PlayerRefusedException ex)
            {
                _wantPlay = false;
                _live = null;
                refused = ex;
            }
            published = PublishLocked();
        }
        Raise(published);
        Wake();
        if (refused is not null) throw new PlayerRefusedException(refused.Message, refused);
    }

    // ----------------------------------------------------------------------------------- transport (lock held)

    private void PlayLiveLocked(ILiveFeed feed)
    {
        if (_failure is not null) throw new PlayerRefusedException(_failure);
        if (_deviceError is not null) throw new PlayerRefusedException(_deviceError);
        if (_wantPlay) return;
        if (!feed.KeepingStems) _liveAtEdge = true;
        long anchor = _liveAtEdge ? feed.LiveEdge : Math.Max(_pos, feed.OldestAvailable);
        _wantPlay = true;
        _rest = Rest.Paused;
        try { BeginLiveRunLocked(anchor); }
        catch (PlayerRefusedException)
        {
            _wantPlay = false;
            _live = null;
            throw;
        }
    }

    private void PauseLiveLocked(ILiveFeed feed)
    {
        if (!_wantPlay) return;
        _pos = Math.Max(0, PositionLocked());
        StopRunLocked();
        _rest = Rest.Paused;
        // Without kept stems there is nothing to come back to: the next Play follows the live edge again.
        _liveAtEdge = !feed.KeepingStems;
    }

    private void SeekLiveLocked(ILiveFeed feed, double seconds)
    {
        long target = double.IsFinite(seconds) ? (long)Math.Round(seconds * _sampleRate) : long.MaxValue;
        long edge = feed.LiveEdge;
        if (target >= edge)
        {
            _liveAtEdge = true;
            if (_wantPlay) BeginLiveRunLocked(edge);
            else _pos = Math.Max(0, edge);
            return;
        }
        if (!feed.KeepingStems) throw new PlayerRefusedException(RewindNeedsKeptStems);
        target = Math.Max(target, feed.OldestAvailable);
        _liveAtEdge = false;
        if (_wantPlay) BeginLiveRunLocked(target);
        else _pos = target;
    }

    /// <summary>
    /// Starts a run at <paramref name="anchor"/> on the session's timeline: new generation, a first queue, the device
    /// started. Lock held.
    /// </summary>
    /// <remarks>
    /// A stopped output device takes 20 to 50 ms to start. Following the live edge, an edge read before the start would
    /// play that much late for the whole run, so the device is started on a silent queue instead and the edge is read
    /// once it is playing (<see cref="FinishPrimingLocked"/>, from the feeder). Away from the edge (a rewound kept
    /// session) the anchor is a place on the timeline, not a time, so the run starts there at once as in file mode.
    /// </remarks>
    private void BeginLiveRunLocked(long anchor)
    {
        var feed = _liveFeed!;
        bool wasPriming = _priming;
        _priming = false;
        EnsureEngineLocked();
        _generation++;
        _audio.Flush(_generation);
        _buffering = false;
        _underrunsSeen = _audio.Clock.Underruns;
        if (_liveAtEdge && (wasPriming || _audio.Status != Platform.AudioEngineStatus.Running))
        {
            _live = null;
            _pos = Math.Max(0, anchor); // what the snapshot shows until the edge is read
            _priming = true;
            QueueSilenceLocked(LiveTargetFrames);
            StartEngineLocked();
            return;
        }
        PlayFromLocked(feed, anchor);
    }

    /// <summary>Queues the first audio from <paramref name="anchor"/> on the current generation and plays it. Lock held.</summary>
    private void PlayFromLocked(ILiveFeed feed, long anchor)
    {
        _anchor = anchor;
        _fed = anchor;
        FeedLiveLocked(feed, LiveTargetFrames);
        StartEngineLocked();
        _live = new LiveRun(_generation, _anchor, long.MaxValue, _sampleRate);
        if (_liveAtEdge) feed.ObserveLivePlayhead(anchor, restarted: true);
    }

    /// <summary>
    /// The device has started playing the silent queue: drop the rest of it, read the live edge now and play from there.
    /// Underruns while priming were silence running out, not audio, so they are not counted. Lock held.
    /// </summary>
    private void FinishPrimingLocked(ILiveFeed feed)
    {
        _priming = false;
        _generation++;
        _audio.Flush(_generation);
        _underrunsSeen = _audio.Clock.Underruns;
        PlayFromLocked(feed, feed.LiveEdge);
    }

    /// <summary>Queues <paramref name="frames"/> frames of silence on the current generation. Lock held.</summary>
    private void QueueSilenceLocked(long frames)
    {
        int width = _sources.Length * 2;
        Array.Clear(_block);
        while (frames > 0)
        {
            int n = (int)Math.Min(frames, _options.BlockFrames);
            int accepted = _audio.Write(_block.AsSpan(0, n * width), _generation);
            frames -= accepted;
            if (accepted < n) break;
        }
    }

    /// <summary>One feeder step in live mode: report the playhead for drift tracking and top the queue up. Lock held.</summary>
    private (PlayerSnapshot, long)? PumpLiveLocked(ILiveFeed feed)
    {
        if (_audio.Status == Platform.AudioEngineStatus.Lost)
        {
            DeviceLostLocked(null);
            return PublishLocked();
        }
        var clock = _audio.Clock;
        if (clock.Generation != _generation) return null;
        if (_priming)
        {
            if (clock.FramesPlayed > 0) FinishPrimingLocked(feed);
            return null;
        }
        if (clock.Underruns > _underrunsSeen)
        {
            _underruns += clock.Underruns - _underrunsSeen;
            _underrunsSeen = clock.Underruns;
            _log.LogWarning("the audio device ran out of audio in live mode ({Count} so far)", _underruns);
        }
        long played = clock.FramesPlayed;
        if (_liveAtEdge) feed.ObserveLivePlayhead(_anchor + played, restarted: false);
        long queued = _fed - _anchor - played;
        if (queued < LiveTargetFrames) FeedLiveLocked(feed, LiveTargetFrames - queued);
        return null;
    }

    /// <summary>Reads up to <paramref name="maxFrames"/> frames from the feed at <c>_fed</c> and queues them. Lock held.</summary>
    private void FeedLiveLocked(ILiveFeed feed, long maxFrames)
    {
        int width = _sources.Length * 2;
        while (maxFrames > 0)
        {
            int n = (int)Math.Min(maxFrames, _options.BlockFrames);
            feed.Read(_fed, _block, n);
            int accepted = _audio.Write(_block.AsSpan(0, n * width), _generation);
            _fed += accepted;
            maxFrames -= accepted;
            if (accepted < n) break;
        }
    }

    /// <summary>The live block of the snapshot, with the counters as they are now.</summary>
    private PlayerLive LiveInfo(ILiveFeed feed, bool atEdge)
    {
        var note = _liveNote;
        return new PlayerLive(
            feed.SourceName,
            (double)feed.DelaySamples / feed.SampleRate,
            feed.KeepingStems,
            SecondsCaptured: (double)feed.CapturedSamples / feed.SampleRate,
            AtLiveEdge: atEdge,
            LateWindows: feed.LateWindows,
            Notice: note?.Message,
            NoticeKind: note?.Kind);
    }
}
