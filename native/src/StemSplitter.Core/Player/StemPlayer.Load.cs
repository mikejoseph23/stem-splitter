using StemSplitter.Core.Jobs;
using StemSplitter.Core.Library;
using StemSplitter.Core.Mixer;
using StemSplitter.Core.Localization;

namespace StemSplitter.Core.Player;

public sealed partial class StemPlayer
{
    /// <inheritdoc />
    public Task<PlayerTrack?> LoadFileAsync(string path, string? title = null, CancellationToken ct = default) =>
        LoadAsync(() => _jobs.Submit(path, title), ct);

    /// <inheritdoc />
    public Task<PlayerTrack?> LoadTrackAsync(string trackId, CancellationToken ct = default) =>
        LoadAsync(() => _jobs.Resume(trackId), ct);

    private async Task<PlayerTrack?> LoadAsync(Func<TrackInfo> open, CancellationToken ct)
    {
        long epoch;
        (PlayerSnapshot, long) published;
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_liveFeed is not null) throw new PlayerRefusedException(CoreText.Get("Player.StopLiveFirst"));
            epoch = ++_epoch;
            // Loading a track stops the one that was playing and leaves the new one paused (BACKLOG.md).
            StopRunLocked();
            ClearTrackLocked();
            _opening = true;
            _failure = null;
            published = PublishLocked();
        }
        Raise(published);

        TrackInfo info;
        try
        {
            // Registering a file decodes it, which takes seconds: never on the caller's thread, which may be the UI's.
            info = await Task.Run(open, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            (PlayerSnapshot, long)? failed = null;
            lock (_gate)
            {
                if (epoch == _epoch)
                {
                    _opening = false;
                    if (ex is not OperationCanceledException) _failure = ex.Message;
                    failed = PublishLocked();
                }
            }
            if (failed is { } f) Raise(f);
            throw;
        }

        PlayerTrack? track;
        lock (_gate)
        {
            if (epoch != _epoch || _disposed) return null; // a later load took over
            AttachLocked(info);
            published = PublishLocked();
            track = published.Item1.Track;
        }
        Raise(published);
        Wake();
        return track;
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    /// <summary>Forgets the open track. Lock held. The master fader stays.</summary>
    private void ClearTrackLocked()
    {
        _jobSubscription?.Dispose();
        _jobSubscription = null;
        StopTempoLocked();
        ResetTrainerLocked();
        _info = null;
        _sources = [];
        _ready = [];
        _numSamples = 0;
        _stems = [];
        _pos = 0;
        _rest = Rest.Ready;
        _separationError = null;
        _chunkIndex = -1;
        _askedChunk = -1;
        _loopSet = false;
        _loopOn = false;
    }

    /// <summary>Makes <paramref name="info"/> the open track, paused at 0, with the saved mixer restored by stem name. Lock held.</summary>
    private void AttachLocked(TrackInfo info)
    {
        _opening = false;
        _failure = null;
        _info = info;
        _sources = info.Sources.ToArray();
        _ready = info.ChunksReady.ToArray();
        _numSamples = info.NumSamples;
        _chunkSamples = info.ChunkSamples;
        _sampleRate = info.SampleRate;
        _pos = 0;
        _rest = Rest.Ready;
        _wantPlay = false;
        _buffering = false;
        _live = null;
        _askedChunk = -1;
        _chunkIndex = -1;

        var mix = MixerLogic.RestoreMix(_savedMixer, _sources);
        _stems = mix.Stems.ToArray();
        _masterDb = mix.MasterDb;

        int width = _sources.Length * 2;
        if (_chunk.Length < width * _chunkSamples) _chunk = new float[width * _chunkSamples];
        if (_block.Length < EngineWidth * _options.BlockFrames) _block = new float[EngineWidth * _options.BlockFrames];
        LoadTrackTempoLocked(info.Id);
        RestoreLoopLocked();

        _jobSubscription = _jobs.Subscribe(info.Id, OnJobEvent);
        var status = _jobs.Status(info.Id);
        if (status.State == JobState.Error) _separationError = status.Error ?? CoreText.Get("Player.SeparationStopped");
        RefreshReadyLocked(); // chunks that finished between the library's answer and the subscription
        StartTempoLocked(info);
        if (_engineOpen && _openStems == EngineStems) ApplyGainsLocked();
    }

    /// <summary>Re-reads which chunks are separated. Lock held. Returns true when a flag changed or the track vanished.</summary>
    private bool RefreshReadyLocked()
    {
        if (_info is null) return false;
        var fresh = _library.TryInfo(_info.Id);
        if (fresh is null)
        {
            FailLocked(CoreText.Get("Player.TrackGone"));
            return true;
        }
        bool changed = false;
        for (int i = 0; i < _ready.Length && i < fresh.ChunksReady.Count; i++)
        {
            if (fresh.ChunksReady[i] && !_ready[i])
            {
                _ready[i] = true;
                changed = true;
            }
        }
        if (changed) TempoChunksLocked();
        return changed;
    }

    private bool IsReadyLocked(int index)
    {
        if (_ready[index]) return true;
        RefreshReadyLocked();
        return _failure is null && _ready[index];
    }

    // ------------------------------------------------------------------------------------ job events

    private void OnJobEvent(JobEvent e)
    {
        (PlayerSnapshot, long)? published = null;
        lock (_gate)
        {
            if (_disposed || _info is null || e.TrackId != _info.Id) return;
            bool changed = false;
            switch (e.Type)
            {
                case JobEventType.ChunkReady:
                    if (e.Index is int i && (uint)i < (uint)_ready.Length && !_ready[i])
                    {
                        _ready[i] = true;
                        changed = true;
                        TempoChunksLocked();
                    }
                    break;
                case JobEventType.Done:
                    changed = RefreshReadyLocked();
                    break;
                case JobEventType.Error:
                    _separationError = string.IsNullOrWhiteSpace(e.Message) ? CoreText.Get("Player.SeparationStopped") : e.Message;
                    FailIfStuckLocked();
                    changed = true;
                    break;
            }
            if (changed) published = PublishLocked();
        }
        if (published is { } p) Raise(p);
        Wake();
    }

    /// <summary>
    /// A separation error is fatal only when the player is waiting on audio that will now never come: splitting on the
    /// CPU tier, waiting for the first chunk, or buffering. A track that is playing separated audio carries on until it
    /// reaches the gap. Lock held.
    /// </summary>
    private void FailIfStuckLocked()
    {
        if (_separationError is null || _failure is not null || _info is null) return;
        var status = StatusLocked();
        if (status is PlayerStatus.Splitting or PlayerStatus.Buffering || (status == PlayerStatus.Loading && !_opening))
            FailLocked(_separationError);
    }

    /// <summary>Stops everything and puts the player in <see cref="PlayerStatus.Error"/>. Lock held.</summary>
    private void FailLocked(string message)
    {
        StopRunLocked();
        _failure = message;
    }
}
