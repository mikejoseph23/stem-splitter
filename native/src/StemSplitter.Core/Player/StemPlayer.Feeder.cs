using Microsoft.Extensions.Logging;
using StemSplitter.Core.Library;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Localization;

namespace StemSplitter.Core.Player;

public sealed partial class StemPlayer
{
    private volatile bool _pumpHint;

    /// <summary>
    /// Starts the feeder thread (idempotent; nothing when <see cref="PlayerOptions.RunFeeder"/> is off), and, once, drops
    /// the saved tempos of tracks no longer in the library (on a pool thread).
    /// </summary>
    public void Start()
    {
        PruneTrackTemposOnce();
        if (!_options.RunFeeder) return;
        lock (_gate)
        {
            if (_feeder is not null || _disposed) return;
            _stopFeeder = false;
            _feeder = new Thread(FeederLoop) { Name = "stem-player-feeder", IsBackground = true };
            _feeder.Start();
        }
    }

    private void Wake()
    {
        _pumpHint = _wantPlay;
        if (_wake.CurrentCount == 0)
        {
            try { _wake.Release(); }
            catch (ObjectDisposedException) { /* shutting down */ }
        }
    }

    private void FeederLoop()
    {
        var idle = TimeSpan.FromMilliseconds(250);
        while (true)
        {
            try { _wake.Wait(_pumpHint ? _options.FeederInterval : idle); }
            catch (ObjectDisposedException) { return; }
            if (Volatile.Read(ref _stopFeeder)) return;
            try { Pump(); }
            catch (Exception ex) { _log.LogError(ex, "the player's feeder failed"); }
        }
    }

    /// <summary>
    /// One feeder step: tops the audio engine's queue up to about a second, notices the end of the track, stalls into
    /// <see cref="PlayerStatus.Buffering"/> when the next chunk is not ready, and resumes by itself when it is. The feeder
    /// thread calls this every few milliseconds; tests that run without the thread call it after moving the manual clock.
    /// </summary>
    public void Pump()
    {
        (PlayerSnapshot, long)? published;
        lock (_gate)
        {
            published = WatchSongLocked();
        }
        if (published is { } gone) Raise(gone);
        lock (_gate)
        {
            if (_disposed || !_wantPlay || (_info is null && _liveFeed is null)) return;
            try { published = _liveFeed is { } feed ? PumpLiveLocked(feed) : PumpLocked(); }
            catch (PlayerRefusedException ex)
            {
                // The device could not be reopened to resume: stop, and tell the caller who asks.
                _log.LogWarning(ex, "could not continue playing");
                _wantPlay = false;
                _buffering = false;
                _live = null;
                _rest = Rest.Paused;
                published = PublishLocked();
            }
        }
        if (published is { } p) Raise(p);
        _pumpHint = _wantPlay;
    }

    private long _watchedAt, _touchedAt; // Environment.TickCount64

    /// <summary>
    /// Also while paused: looks twice a second whether the open song was deleted, here or in another app, and lets it go;
    /// once a minute marks it as in use, so that nobody cleans it up.
    /// </summary>
    private (PlayerSnapshot, long)? WatchSongLocked()
    {
        long now = Environment.TickCount64;
        if (_disposed || _info is null || _failure is not null || now - _watchedAt < 450) return null;
        _watchedAt = now;
        if (!_library.IsPresent(_info.Id))
        {
            FailLocked(CoreText.Get("Player.TrackGone"));
            return PublishLocked();
        }
        if (now - _touchedAt >= 60_000)
        {
            _touchedAt = now;
            try { _library.Touch(_info.Id); }
            catch (TrackNotFoundException) { } // the next look notices
        }
        return null;
    }

    private (PlayerSnapshot, long)? PumpLocked()
    {
        // The speed trainer counts the passes heard: a step changes the speed (announced), a pass alone moves without a
        // change event, like the position.
        bool stepped = TickTrainerLocked(catchUp: false, out bool passMoved);
        var published = PumpRunLocked();
        if (published is null && stepped) return PublishLocked();
        if (published is null && passMoved) _snapshot = _snapshot with { Trainer = TrainerInfoLocked() };
        return published;
    }

    private (PlayerSnapshot, long)? PumpRunLocked()
    {
        if (_audio.Status == AudioEngineStatus.Lost)
        {
            DeviceLostLocked(null);
            return PublishLocked();
        }

        if (_buffering)
        {
            int needed = ChunkAt(_pos);
            if (!IsReadyLocked(needed))
            {
                FailIfStuckLocked();
                return _failure is null ? null : PublishLocked();
            }
            BeginRunLocked();
            return PublishLocked();
        }

        var clock = _audio.Clock;
        if (clock.Generation != _generation) return null; // a flush is still taking effect
        long played = clock.FramesPlayed;
        long queued = _outFed - played;
        if (clock.Underruns > _underrunsSeen)
        {
            // The device running dry after the last sample of the track is the end of the track, not a dropout.
            bool atEnd = !_runLooping && _fed >= _numSamples && queued <= 0;
            if (!atEnd)
            {
                _underruns += clock.Underruns - _underrunsSeen;
                _log.LogWarning("the audio device ran out of audio ({Count} so far)", _underruns);
            }
            _underrunsSeen = clock.Underruns;
        }

        if (queued < TargetFrames && (_fed < _numSamples || _runLooping)) FeedLocked(TargetFrames - queued);
        if (_failure is not null) return PublishLocked();

        // Everything queued has been taken, and the time stretcher (at a speed other than 1) has played what it held.
        bool drained = _outFed - played <= 0 && clock.HeldFrames < 1;
        if (!_runLooping && _fed >= _numSamples && drained)
        {
            FinishLocked();
            return PublishLocked();
        }
        if (_stalledChunk >= 0)
        {
            RequestChunkLocked(_stalledChunk, force: false);
            if (drained)
            {
                // Everything queued has played and the next chunk is not there: wait for it with the device stopped.
                _pos = _fed;
                _buffering = true;
                _live = null;
                StopEngineLocked();
                FailIfStuckLocked();
                return PublishLocked();
            }
        }
        return null;
    }

    private int ChunkAt(long sample) => Mixer.MixerLogic.ChunkIndexAt(sample, _chunkSamples, _numSamples);

    // ----------------------------------------------------------------------------------------- feeding

    /// <summary>
    /// Hands up to <paramref name="maxFrames"/> frames from <c>_fed</c> on to the engine, reading chunks from the
    /// library as it crosses into them. Goes back to the loop's start at its end while looping. Stops at the end of the
    /// track, when the engine's queue is full, or at a chunk that is not separated (<c>_stalledChunk</c>). Allocates
    /// nothing. Lock held.
    /// </summary>
    private void FeedLocked(long maxFrames)
    {
        int width = EngineWidth;
        _stalledChunk = -1;
        while (maxFrames > 0 && _failure is null)
        {
            if (_leadFed < _leadFrames)
            {
                // The count-in's clicks come first, in the same stream, so the music starts on the beat.
                int lead = (int)Math.Min(Math.Min(maxFrames, _leadFrames - _leadFed), _options.BlockFrames);
                FillClickBlock(lead, width);
                int clicked = _audio.Write(_block.AsSpan(0, lead * width), _generation);
                _leadFed += clicked;
                _outFed += clicked;
                maxFrames -= clicked;
                if (clicked < lead) break; // the engine's queue is full
                continue;
            }
            if (_runLooping && _fed >= _runLoopEnd) WrapLocked();
            if (_fed >= _numSamples) break;
            int index = (int)(_fed / _chunkSamples);
            if (_chunkIndex != index && !LoadChunkLocked(index))
            {
                if (_failure is null) _stalledChunk = index;
                break;
            }
            int offset = (int)(_fed - (long)index * _chunkSamples);
            int n = (int)Math.Min(Math.Min(maxFrames, _chunkLength - offset), _options.BlockFrames);
            if (_runLooping) n = (int)Math.Min(n, _runLoopEnd - _fed);
            Interleave(offset, n, width);
            if (_runLooping) ApplyLoopFades(_fed, n, width);
            int accepted = _audio.Write(_block.AsSpan(0, n * width), _generation);
            _fed += accepted;
            _outFed += accepted;
            maxFrames -= accepted;
            if (accepted < n) break; // the engine's queue is full
        }
    }

    /// <summary>Copies <paramref name="n"/> frames of the loaded chunk, from <paramref name="offset"/>, into the interleaved block.</summary>
    private void Interleave(int offset, int n, int width)
    {
        var source = _chunk;
        var block = _block;
        int stride = _chunkLength;
        int stems = _sources.Length * 2;
        for (int f = 0; f < n; f++)
        {
            int at = offset + f;
            int d = f * width;
            for (int k = 0; k < stems; k++) block[d + k] = source[k * stride + at];
            for (int k = stems; k < width; k++) block[d + k] = 0; // the click channel is silent under the music
        }
    }

    /// <summary>Reads a chunk into the reusable buffer. False when it is not separated yet or the read failed (<c>_failure</c> says which). Lock held.</summary>
    private bool LoadChunkLocked(int index)
    {
        if (!IsReadyLocked(index)) return false;
        string id = _info!.Id;
        try
        {
            int n = _library.ChunkLength(id, index);
            _library.ReadChunk(id, index, _chunk.AsSpan(0, _sources.Length * 2 * n));
            _chunkIndex = index;
            _chunkLength = n;
            return true;
        }
        catch (ChunkNotReadyException)
        {
            _ready[index] = false; // another process's flag was not what it seemed; wait for it again
            return false;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or TrackNotFoundException)
        {
            _log.LogError(ex, "could not read chunk {Chunk} of {Track}", index, id);
            FailLocked(CoreText.Format("Player.ReadFailed", ex.Message));
            return false;
        }
    }
}
