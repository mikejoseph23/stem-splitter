using Microsoft.Extensions.Logging;
using StemSplitter.Core.Mixer;

namespace StemSplitter.Core.Player;

public sealed partial class StemPlayer
{
    // Live mode plays an ILiveFeed instead of a library track. Everything after the feed is the file player's: the same
    // audio engine, the same mixer state and gains, the same meters and the same transport calls. The playhead is on the
    // session's timeline (sample 0 is the first captured sample). Following the live edge, frame j of a run plays sample
    // anchor + j with anchor = the feed's live edge when the run began, so every sample sounds D after its capture.
    // With kept stems, Pause and Seek work inside the session; Seek to the live edge (or GoLive) follows it again.

    /// <summary>Sentence for a rewind without kept stems.</summary>
    public const string RewindNeedsKeptStems = "Turn on \"keep live stems\" in Settings to rewind a live session.";

    private volatile ILiveFeed? _liveFeed;
    private volatile LiveNote? _liveNote;
    private bool _liveAtEdge;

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
            try { BeginLiveRunLocked(feed.LiveEdge); }
            catch (PlayerRefusedException ex)
            {
                _wantPlay = false;
                _live = null;
                refused = ex;
            }
            if (_engineOpen && _openStems == _sources.Length) ApplyGainsLocked();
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
            _failure = string.IsNullOrWhiteSpace(message) ? "Live capture stopped working." : message;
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
        Platform.CaptureEventKind.FormatChanged => "The audio format of the source changed; the capture carries on.",
        Platform.CaptureEventKind.DeviceChanged => "The audio device changed; the capture carries on.",
        Platform.CaptureEventKind.SourceQuit => "The captured app quit. Nothing is captured until it plays again; stop the capture to leave live mode.",
        Platform.CaptureEventKind.SilenceSuspected => "Only silence is arriving from the source. It may be paused, or the system may be refusing the capture.",
        _ => "The capture reported a change.",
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
            var feed = _liveFeed ?? throw new PlayerRefusedException("No live capture is running.");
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

    /// <summary>Starts a run at <paramref name="anchor"/> on the session's timeline: new generation, a first queue, the device started. Lock held.</summary>
    private void BeginLiveRunLocked(long anchor)
    {
        var feed = _liveFeed!;
        EnsureEngineLocked();
        _generation++;
        _audio.Flush(_generation);
        _anchor = anchor;
        _fed = anchor;
        _buffering = false;
        _underrunsSeen = _audio.Clock.Underruns;
        FeedLiveLocked(feed, LiveTargetFrames);
        StartEngineLocked();
        _live = new LiveRun(_generation, _anchor, long.MaxValue, _sampleRate);
        if (_liveAtEdge) feed.ObserveLivePlayhead(anchor, restarted: true);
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
