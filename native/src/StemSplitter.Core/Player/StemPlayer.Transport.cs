using Microsoft.Extensions.Logging;
using StemSplitter.Core.Jobs;
using StemSplitter.Core.Mixer;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Localization;

namespace StemSplitter.Core.Player;

public sealed partial class StemPlayer
{
    private int TargetFrames => Math.Max(1, (int)(_options.TargetQueuedSeconds * _sampleRate));

    // -------------------------------------------------------------------------------------- transport

    /// <inheritdoc />
    public void Play()
    {
        (PlayerSnapshot, long) published;
        PlayerRefusedException? refused = null;
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_liveFeed is { } feed)
            {
                try { PlayLiveLocked(feed); }
                catch (PlayerRefusedException ex) { refused = ex; }
            }
            else if (!PlayFileLocked(ref refused))
            {
                return;
            }
            published = PublishLocked();
        }
        Raise(published);
        Wake();
        if (refused is not null) throw new PlayerRefusedException(refused.Message, refused);
    }

    /// <summary>Play in file mode. False when nothing changed (already playing). Lock held.</summary>
    private bool PlayFileLocked(ref PlayerRefusedException? refused)
    {
        if (_failure is not null) throw new PlayerRefusedException(_failure);
        if (_info is null) throw new PlayerRefusedException(CoreText.Get(_opening ? "Player.StillOpening" : "Player.OpenTrackFirst"));
        if (_deviceError is not null) throw new PlayerRefusedException(_deviceError);
        var policy = _tier.Current;
        if (!policy.PlayWhileSplitting && !IsComplete)
            throw new PlayerRefusedException(policy.PlayWhileSplittingReason ?? CoreText.Get("Player.StillSeparating"));
        if (_wantPlay) return false;

        if (_pos >= _numSamples - (long)Math.Round(_options.RestartThresholdSeconds * _sampleRate)) _pos = 0;
        bool countIn = CountInWantedLocked();
        if (countIn)
        {
            ApplyLoopStartLocked();
            var plan = PlanCountInLocked();
            if (plan.PreRoll)
            {
                // No tempo to click: start a little early and let the music count you in.
                _pos = plan.Start;
                countIn = false;
            }
        }
        _wantPlay = true;
        var before = _rest;
        _rest = Rest.Paused;
        try { BeginRunLocked(countIn); }
        catch (PlayerRefusedException ex)
        {
            // The caller is told why; a lost device also stays in the snapshot (DeviceLostLocked).
            _wantPlay = false;
            _live = null;
            _rest = before;
            refused = ex;
        }
        return true;
    }

    /// <inheritdoc />
    public void Pause()
    {
        (PlayerSnapshot, long) published;
        lock (_gate)
        {
            ThrowIfDisposed();
            if (!_wantPlay) return;
            if (_liveFeed is { } feed)
            {
                PauseLiveLocked(feed);
            }
            else
            {
                _pos = PositionLocked();
                StopRunLocked();
                _rest = Rest.Paused;
            }
            published = PublishLocked();
        }
        Raise(published);
    }

    /// <inheritdoc />
    public void Seek(double seconds)
    {
        (PlayerSnapshot, long) published;
        PlayerRefusedException? refused = null;
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_liveFeed is { } feed)
            {
                try { SeekLiveLocked(feed, seconds); }
                catch (PlayerRefusedException ex) when (ex.Message != RewindNeedsKeptStems)
                {
                    _wantPlay = false;
                    _live = null;
                    refused = ex;
                }
            }
            else
            {
                SeekFileLocked(seconds, ref refused);
            }
            published = PublishLocked();
        }
        Raise(published);
        Wake();
        if (refused is not null) throw new PlayerRefusedException(refused.Message, refused);
    }

    /// <summary>Seek in file mode. Lock held.</summary>
    private void SeekFileLocked(double seconds, ref PlayerRefusedException? refused)
    {
        if (_failure is not null) throw new PlayerRefusedException(_failure);
        if (_info is null) throw new PlayerRefusedException(CoreText.Get(_opening ? "Player.StillOpening" : "Player.OpenTrackFirst"));

        SeekFileLocked(MixerLogic.SecondsToSample(seconds, _sampleRate, _numSamples), ref refused);
    }

    /// <summary>Moves the playhead of the open track to <paramref name="target"/> (a sample in it), going on playing if it was. Lock held.</summary>
    private void SeekFileLocked(long target, ref PlayerRefusedException? refused)
    {
        bool wasPlaying = _wantPlay;
        _pos = target;
        _live = null;
        if (_rest == Rest.Ended) _rest = Rest.Paused;

        if (target >= _numSamples)
        {
            if (wasPlaying) FinishLocked();
        }
        else
        {
            int index = MixerLogic.ChunkIndexAt(target, _chunkSamples, _numSamples);
            if (!IsReadyLocked(index)) RequestChunkLocked(index, force: true);
            if (wasPlaying && _failure is null)
            {
                try { BeginRunLocked(); }
                catch (PlayerRefusedException ex)
                {
                    _wantPlay = false;
                    refused = ex;
                }
            }
        }
    }

    // ------------------------------------------------------------------------------------------ runs

    /// <summary>
    /// Starts feeding from <c>_pos</c>: a new generation (so nothing queued before is ever played), a first second of
    /// audio queued, then the device started. When the chunk under the playhead is not separated nothing is queued; the
    /// player asks for it and waits in <see cref="PlayerStatus.Buffering"/>. With <paramref name="countIn"/> the run opens
    /// with the count-in's clicks (see <c>StemPlayer.CountIn.cs</c>), placed on the song's beat. Lock held.
    /// </summary>
    private void BeginRunLocked(bool countIn = false, long leadSkip = 0)
    {
        CatchUpTrainerLocked(); // the run being replaced, while the clock is still on it
        EnsureEngineLocked();
        _beatFrames = 0;
        _leadFrames = 0;
        _leadBeats = 0;
        if (countIn)
        {
            var plan = PlanCountInLocked();
            if (plan.PreRoll) countIn = false; // the grid changed since play was pressed; the run just plays
            else
            {
                _pos = plan.Start;
                _beatFrames = plan.BeatFrames;
                _leadFrames = plan.LeadFrames;
                _leadBeats = plan.Beats;
            }
        }
        _generation++;
        _audio.Flush(_generation);
        _anchor = _pos;
        _fed = _pos;
        _outFed = 0;
        long skip = countIn ? Math.Min(leadSkip, _leadFrames) : 0;
        _leadFed = skip; // a count-in that starts again partway (a loop change) carries on from its beat
        StartRunLoopLocked();
        _askedChunk = -1;
        _stalledChunk = -1;
        _buffering = false;
        _underrunsSeen = _audio.Clock.Underruns;

        FeedLocked(TargetFrames);
        if (_failure is not null)
        {
            _wantPlay = false;
            _live = null;
            return;
        }

        if (_outFed > 0)
        {
            StartEngineLocked();
            _live = FileRunLocked(_anchor, -skip, _leadFrames, _beatFrames, _leadBeats);
            // The clicks play while the first chunk separates: ask for it now, so the music is there when they end.
            if (_leadFrames > 0 && !IsReadyLocked(ChunkAt(_pos))) RequestChunkLocked(ChunkAt(_pos), force: false);
            return;
        }

        // Nothing is separated at the playhead yet.
        _buffering = true;
        _live = null;
        StopEngineLocked();
        RequestChunkLocked(_stalledChunk, force: false);
    }

    /// <summary>Stops the audio and clears the run; the playhead is wherever <c>_pos</c> says. Lock held.</summary>
    private void StopRunLocked()
    {
        CatchUpTrainerLocked();
        _wantPlay = false;
        _buffering = false;
        _priming = false;
        _live = null;
        _runLooping = false;
        _leadFrames = 0;
        _leadFed = 0;
        _leadBeats = 0;
        if (_engineOpen)
        {
            StopEngineLocked();
            try { _audio.Flush(++_generation); }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException) { _log.LogDebug(ex, "flush after stop failed"); }
        }
    }

    /// <summary>The playhead reached the end: stop, sit at the end, and play again starts over. Lock held.</summary>
    private void FinishLocked()
    {
        StopRunLocked();
        _pos = _numSamples;
        _rest = Rest.Ended;
    }

    private void StartEngineLocked()
    {
        if (_audio.Status == AudioEngineStatus.Running) return;
        try { _audio.Start(); }
        catch (InvalidOperationException ex)
        {
            DeviceLostLocked(ex.Message);
            throw new PlayerRefusedException(ex.Message, ex);
        }
    }

    private void StopEngineLocked()
    {
        if (MonitorKeepsDeviceRunningLocked()) return; // monitoring is on: the device keeps running, silent, so you still hear yourself
        try { _audio.Stop(); }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException) { _log.LogDebug(ex, "stop failed"); }
    }

    /// <summary>Asks the job manager to separate this chunk next, once per stall unless <paramref name="force"/>. Lock held.</summary>
    private void RequestChunkLocked(int index, bool force)
    {
        if (_info is null || index < 0) return;
        if (!force && _askedChunk == index) return;
        _askedChunk = index;
        try { _jobs.SetPriority(_info.Id, index); }
        catch (Exception ex) { _log.LogWarning(ex, "could not ask for chunk {Chunk} of {Track}", index, _info.Id); }
    }
}
