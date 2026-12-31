using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Library;

namespace StemSplitter.Core.Jobs;

/// <summary>
/// One worker thread that owns the <see cref="ISeparator"/> and separates tracks chunk by chunk into the library.
/// The scheduling rules are the header of <c>stem_splitter/jobs.py</c>:
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Only one chunk is computed at a time. The active track is the one most recently submitted, resumed or
/// prioritized; its next chunk is the first missing chunk at or after its priority index, wrapping to the start when
/// it runs off the end.</item>
/// <item>Switching to another track pauses the previous one (progress is in the library). When the active track
/// completes, the most recently active unfinished track resumes by itself.</item>
/// <item><see cref="SetPriority"/> takes effect once the chunk in flight has been committed; the worker picks each next
/// chunk fresh.</item>
/// <item>A failure in one track becomes an <see cref="JobEventType.Error"/> event for it and the worker carries on.</item>
/// <item>Several processes may share a library. Before computing a track the worker takes its writer lock; if another
/// process holds it, the track is followed instead (<c>meta.json</c> re-read about twice a second, with
/// <see cref="JobEventType.ChunkReady"/> in index order and <see cref="JobEventType.Done"/> as flags appear). If that
/// lock goes stale or is released with the track unfinished, this process takes over and computes the rest.</item>
/// </list>
/// Subscribers are called one event at a time from a dedicated thread, in the order events happened, so a slow handler
/// delays later events but never the worker.
/// </remarks>
public sealed partial class JobManager : IJobManager, ISplitRequests, IDisposable
{
    private readonly StemLibrary _library;
    private readonly Func<ISeparator> _separatorSource;
    private readonly object _separatorGate = new();
    private ISeparator? _separator; // resolved on first use; a failed attempt is not remembered, so installing a model later works
    private readonly IAudioDecoder _decoder;
    private readonly JobManagerOptions _options;
    private readonly ILogger _log;

    private readonly object _gate = new();
    private readonly Dictionary<string, Job> _jobs = new(StringComparer.Ordinal);
    private readonly List<string> _order = new(); // least to most recently activated
    private readonly Dictionary<string, SplitFailure> _errors = new(StringComparer.Ordinal);
    private readonly List<Subscription> _subs = new();
    private List<string> _doneElsewhere = new(); // finished by another process before we began
    private string? _focus; // last loaded or prioritized track, even if complete
    private Thread? _thread;
    private bool _stop;
    private bool _busy;
    private int _pauses; // open Pause leases; the worker picks nothing while any is open

    /// <summary>Builds a manager over a separator that already exists. Call <see cref="Start"/> to begin working.</summary>
    public JobManager(StemLibrary library, ISeparator separator, IAudioDecoder decoder, JobManagerOptions? options = null, ILogger<JobManager>? logger = null)
        : this(library, () => separator, decoder, options, logger)
    {
        _separator = separator;
    }

    /// <summary>
    /// Builds a manager whose separator is created the first time a job needs it, so a host with no model installed can
    /// still list, open and play tracks that are already separated. <paramref name="separatorSource"/> may throw
    /// (<see cref="EngineException"/> with a readable reason); that fails the job that needed it, not the manager, and
    /// it is called again for the next one. Call <see cref="Start"/> to begin working.
    /// </summary>
    public JobManager(StemLibrary library, Func<ISeparator> separatorSource, IAudioDecoder decoder, JobManagerOptions? options = null, ILogger<JobManager>? logger = null)
    {
        _library = library;
        _separatorSource = separatorSource;
        _decoder = decoder;
        _options = options ?? new JobManagerOptions();
        _log = logger ?? NullLogger<JobManager>.Instance;
    }

    private sealed class Job
    {
        public Job(string trackId) => TrackId = trackId;

        public string TrackId { get; }
        public AudioBuffer? Wav { get; set; }

        /// <summary>Null until the original has been decoded, for a song asked for by <see cref="RequestSplit"/>.</summary>
        public ChunkPlan? Plan { get; set; }

        /// <summary>The decoder that made <see cref="Wav"/>.</summary>
        public DecoderKind? Decoder { get; set; }

        /// <summary>That it is also the decoder of the chunks on disk was checked under the writer lock.</summary>
        public bool DecoderMatched { get; set; }

        /// <summary>Who wants this song split; it is dropped when the last one takes the request back.</summary>
        public HashSet<string> Askers { get; } = new(StringComparer.Ordinal);
        public PreparedTrack? Prepared { get; set; }
        public int Priority { get; set; }
        public bool Begun { get; set; } // its first chunk of this run was logged
        public bool Following { get; set; } // another process is the writer
        public HashSet<int> Reported { get; set; } = new(); // chunks already announced while following
    }

    private sealed class Subscription
    {
        public Subscription(string? trackId, Action<JobEvent> handler)
        {
            TrackId = trackId;
            Handler = handler;
        }

        public string? TrackId { get; }
        public Action<JobEvent> Handler { get; }
    }

    // --------------------------------------------------------------------------------------- lifecycle

    /// <summary>Starts the worker thread (idempotent). Jobs queued earlier begin now.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_thread is { IsAlive: true }) return;
            _stop = false;
            _thread = new Thread(Run) { Name = "stem-jobs", IsBackground = true };
            _thread.Start();
            if (_jobs.Values.Any(j => j.Following)) EnsureFollowerLocked();
        }
    }

    /// <summary>
    /// Lets the chunk in flight finish and commit, then stops the worker. <c>meta.json</c> is consistent afterwards: a
    /// chunk is either fully committed or not flagged at all. Queued tracks stay in the library and resume on the next
    /// <see cref="Submit"/> or <see cref="Resume"/>.
    /// </summary>
    public void Stop(TimeSpan? timeout = null)
    {
        Thread? worker, follower;
        lock (_gate)
        {
            _stop = true;
            Monitor.PulseAll(_gate);
            worker = _thread;
            follower = _follower;
        }
        foreach (var thread in new[] { worker, follower })
        {
            if (thread is null || thread == Thread.CurrentThread) continue;
            if (timeout is { } t) thread.Join(t); else thread.Join();
        }
        if (worker is null || !worker.IsAlive)
        {
            lock (_gate) ReleaseLocksLocked();
        }
    }

    /// <summary>Stops the worker and the event thread.</summary>
    public void Dispose()
    {
        Stop(TimeSpan.FromSeconds(30));
        ShutDownEvents();
    }

    private void ReleaseLocksLocked()
    {
        foreach (var id in _jobs.Keys.ToList()) _library.ReleaseWriter(id);
    }

    /// <summary>Blocks until nothing is runnable and no chunk is in flight. False on timeout.</summary>
    public bool WaitIdle(TimeSpan? timeout = null)
    {
        var deadline = timeout is { } t ? DateTime.UtcNow + t : (DateTime?)null;
        lock (_gate)
        {
            while (!(PickRunnableLocked() is null && !_busy && _doneElsewhere.Count == 0))
            {
                if (deadline is null) { Monitor.Wait(_gate); continue; }
                var left = deadline.Value - DateTime.UtcNow;
                if (left <= TimeSpan.Zero || !Monitor.Wait(_gate, left)) return PickRunnableLocked() is null && !_busy && _doneElsewhere.Count == 0;
            }
            return true;
        }
    }

    // ------------------------------------------------------------------------------------ public API

    /// <inheritdoc />
    public TrackInfo Submit(string sourcePath, string? title = null, string? trackId = null)
    {
        sourcePath = Path.GetFullPath(sourcePath);
        ISeparator? separator = null;
        Exception? unavailable = null;
        if (trackId is null)
        {
            // The id carries the model's name. Without a model the name of the one the app would load stands in, so a
            // track that is already separated is still found and opened.
            try { separator = Separator(); }
            catch (Exception ex) when (ex is not OperationCanceledException && _options.FallbackModelId is not null) { unavailable = ex; }
            trackId = StemLibrary.TrackIdForFile(sourcePath, separator?.Name ?? _options.FallbackModelId!);
        }
        bool known;
        lock (_gate) known = KnownLocked(trackId);
        if (known)
        {
            PutBackOriginal(trackId, sourcePath, title);
            lock (_gate)
                if (KnownLocked(trackId)) return ActivateLocked(trackId);
        }
        if (unavailable is not null)
        {
            Fail(trackId, unavailable);
            ExceptionDispatchInfo.Capture(unavailable).Throw();
        }
        try
        {
            if (!_library.Has(trackId)) _library.RequireWritable();
            separator ??= Separator();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Fail(trackId, ex);
            throw;
        }
        var decoded = DecodeOrReport(trackId, sourcePath);
        var wav = decoded.Audio;
        var tags = title is null && _library.Options.Layout == LibraryLayout.Shared ? TagsFor(sourcePath) : TrackTags.Empty;
        string label = title ?? (string.IsNullOrEmpty(tags.Title) ? TitleFor(sourcePath) : FfmpegProbe.LabelFor(tags, sourcePath));
        TrackInfo info;
        try
        {
            info = _library.CreateTrack(new NewTrack(
                trackId, label, separator.Name, separator.Sources.ToArray(), wav.Length, sourcePath, _options.ChunkSamples,
                Artist: string.IsNullOrEmpty(tags.Title) ? null : tags.Artist, SongTitle: tags.Title, Decoder: decoded.Kind));
        }
        catch (SongLibraryException ex)
        {
            Fail(trackId, ex);
            throw;
        }
        NotePinIfFresh(trackId, info, decoded.Kind);
        wav = FitLength(wav, info.NumSamples); // an existing track keeps its stored length
        _library.EnsurePeaks(trackId, wav);
        return Register(trackId, wav, info, decoded.Kind);
    }

    private TrackTags TagsFor(string sourcePath)
    {
        try { return _options.TagsOf?.Invoke(sourcePath) ?? TrackTags.Empty; }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogDebug(ex, "could not read the tags of {Path}", sourcePath);
            return TrackTags.Empty;
        }
    }

    private string TitleFor(string sourcePath)
    {
        try { if (_options.TitleOf?.Invoke(sourcePath) is { Length: > 0 } label) return label; }
        catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogDebug(ex, "could not read the tags of {Path}", sourcePath); }
        return FileNames.Stem(sourcePath);
    }

    private ISeparator Separator()
    {
        lock (_separatorGate)
        {
            return _separator ??= _separatorSource();
        }
    }

    /// <summary>Like <see cref="Submit"/> but decodes off the caller's thread.</summary>
    public Task<TrackInfo> SubmitAsync(string sourcePath, string? title = null, string? trackId = null) =>
        Task.Run(() => Submit(sourcePath, title, trackId));

    /// <inheritdoc />
    public TrackInfo Resume(string trackId)
    {
        lock (_gate)
        {
            if (!_library.Has(trackId)) throw new TrackNotFoundException(trackId);
            if (KnownLocked(trackId)) return ActivateLocked(trackId);
        }
        var decoded = DecodeOrReport(trackId, _library.SourcePath(trackId));
        var info = _library.Info(trackId);
        NotePinIfFresh(trackId, info, decoded.Kind);
        var wav = FitLength(decoded.Audio, info.NumSamples); // trim or zero-pad to the stored length
        _library.EnsurePeaks(trackId, wav);
        return Register(trackId, wav, info, decoded.Kind);
    }

    /// <inheritdoc />
    public void SetPriority(string trackId, int chunk)
    {
        var info = Resume(trackId); // also activates; a no-op decode when already queued
        if (info.Complete) return;
        lock (_gate)
        {
            if (_jobs.TryGetValue(trackId, out var job))
            {
                job.Priority = Math.Max(0, Math.Min(chunk, info.NumChunks - 1));
                Monitor.PulseAll(_gate);
            }
        }
    }

    /// <inheritdoc />
    public JobStatus Status(string trackId)
    {
        lock (_gate)
        {
            if (_errors.TryGetValue(trackId, out var error)) return new JobStatus(JobState.Error, error.Message);
            if (_jobs.ContainsKey(trackId))
                return new JobStatus(CurrentLocked() == trackId ? JobState.Active : JobState.Queued);
            if (_library.Has(trackId))
                return new JobStatus(_library.IsComplete(trackId) ? JobState.Done : JobState.Idle);
            return new JobStatus(JobState.Unknown);
        }
    }

    /// <inheritdoc />
    public string? ActiveTrack
    {
        get { lock (_gate) return CurrentLocked(); }
    }

    /// <inheritdoc />
    public void DeleteTrack(string trackId)
    {
        lock (_gate)
        {
            DropLocked(trackId);
            _errors.Remove(trackId);
            if (_focus == trackId) _focus = null;
            _library.Delete(trackId);
            Monitor.PulseAll(_gate);
        }
        NotifySplit(trackId);
    }

    // ------------------------------------------------------------------------------------- internals

    /// <summary>Adding a song's file again gives it back a lost original. The song opens whether that works or not.</summary>
    private void PutBackOriginal(string trackId, string sourcePath, string? title)
    {
        try { _library.AddSong(new NewSong(trackId, sourcePath, string.IsNullOrEmpty(title) ? FileNames.Stem(sourcePath) : title)); }
        catch (Exception ex) { _log.LogWarning(ex, "the original of {Track} was not put back", trackId); }
    }

    /// <summary>True when submit can skip decoding: queued and decoded already, or complete in the library.</summary>
    private bool KnownLocked(string trackId) =>
        _jobs.TryGetValue(trackId, out var job) && job.Plan is not null && _library.Has(trackId) || (_library.Has(trackId) && _library.IsComplete(trackId));

    /// <summary>
    /// Decodes a track's source. A track that already has separated chunks must be decoded by the decoder that made them
    /// (<see cref="StemLibrary.DecoderOf"/>): another decoder can start a few hundred samples earlier or later, which
    /// would put every chunk still to come out of step with the ones already on disk. A track with no chunk yet has
    /// nothing to misalign and takes whichever decoder the setting picks.
    /// </summary>
    private DecodeResult DecodeOrReport(string trackId, string path)
    {
        try
        {
            DecoderKind? require = null;
            if (_library.Has(trackId) && _library.Info(trackId).ChunksReady.Any(ready => ready)) require = _library.DecoderOf(trackId);
            return _decoder.DecodeFor(path, require);
        }
        catch (Exception ex)
        {
            Fail(trackId, ex);
            throw;
        }
    }

    /// <summary>A track with no separated chunk yet is free to change decoder: record the one that just decoded it.</summary>
    private void NotePinIfFresh(string trackId, TrackInfo info, DecoderKind kind)
    {
        if (info.ChunksReady.Any(ready => ready) || info.IsNewer || _library.Access != LibraryAccess.ReadWrite || _library.IsDecoder(trackId, kind)) return;
        try { _library.SetDecoder(trackId, kind); }
        catch (WriterLockHeldException) { } // another process is at it: MatchDecoder looks again if this one takes over
    }

    /// <summary>Trims or zero-pads a decode to the stored length (the stored length always wins).</summary>
    internal static AudioBuffer FitLength(AudioBuffer wav, long numSamples)
    {
        if (wav.Length == numSamples) return wav;
        var fitted = new AudioBuffer(wav.Channels, numSamples);
        long keep = Math.Min(wav.Length, numSamples);
        for (int c = 0; c < wav.Channels; c++) wav.Channel(c)[..(int)keep].CopyTo(fitted.Channel(c));
        return fitted;
    }

    private TrackInfo Register(string trackId, AudioBuffer wav, TrackInfo info, DecoderKind decoder)
    {
        lock (_gate)
        {
            _errors.Remove(trackId);
            if (info.Complete) return ActivateLocked(trackId);
            if (!_jobs.TryGetValue(trackId, out var job))
            {
                _jobs[trackId] = job = new Job(trackId);
                _log.LogInformation("job {Track}: queued, opened by the person", trackId);
            }
            if (job.Plan is null)
            {
                job.Wav = wav;
                job.Decoder = decoder;
                job.Plan = new ChunkPlan(info.NumSamples, info.ChunkSamples);
            }
            return ActivateLocked(trackId);
        }
    }

    private TrackInfo ActivateLocked(string trackId)
    {
        _focus = trackId;
        if (_jobs.TryGetValue(trackId, out var job))
        {
            job.Askers.Add(UserAsker);
            _order.Remove(trackId);
            _order.Add(trackId);
        }
        _library.Touch(trackId);
        Monitor.PulseAll(_gate);
        NotifySplit(trackId);
        return _library.Info(trackId);
    }

    private string? CurrentLocked()
    {
        for (int i = _order.Count - 1; i >= 0; i--)
            if (_jobs.ContainsKey(_order[i])) return _order[i];
        return null;
    }

    private void DropLocked(string trackId)
    {
        if (_jobs.Remove(trackId, out var job))
        {
            job.Wav = null; // release the decoded audio
            job.Prepared = null;
            _library.ReleaseWriter(trackId);
        }
        _order.Remove(trackId);
    }

    /// <summary>The most recently activated job this process can compute, and its next chunk.</summary>
    private (Job Job, int Index)? PickLocked()
    {
        for (int i = _order.Count - 1; i >= 0; i--)
        {
            if (!_jobs.TryGetValue(_order[i], out var job) || job.Following) continue;
            if (job.Plan is null) return (job, -1); // to be opened first
            IReadOnlyList<int> missing;
            try
            {
                missing = _library.MissingChunks(job.TrackId);
            }
            catch (TrackNotFoundException)
            {
                DropLocked(job.TrackId);
                NotifySplit(job.TrackId); // deleted by another program between two chunks
                return PickLocked();
            }
            if (missing.Count == 0)
            {
                // Completed elsewhere (another process, or a duplicate job).
                DropLocked(job.TrackId);
                _doneElsewhere.Add(job.TrackId);
                Monitor.PulseAll(_gate);
                return PickLocked();
            }
            int next = missing.FirstOrDefault(m => m >= job.Priority, -1);
            return (job, next >= 0 ? next : missing[0]);
        }
        return null;
    }

    /// <summary>The next chunk to compute, or null when there is none or separation is paused (<see cref="Pause"/>).</summary>
    private (Job Job, int Index)? PickRunnableLocked() => _pauses > 0 ? null : PickLocked();

    private void Fail(string trackId, Exception exception)
    {
        var failure = FailureOf(exception);
        _log.LogWarning(exception, "job {Track}: failed, {Kind}", trackId, failure.Kind);
        lock (_gate)
        {
            DropLocked(trackId);
            _errors[trackId] = failure;
        }
        Emit(new JobEvent(JobEventType.Error, trackId, Message: failure.Message));
    }

    private HashSet<string> Protected()
    {
        lock (_gate)
        {
            var protectedIds = new HashSet<string>(_jobs.Keys, StringComparer.Ordinal);
            if (_focus is not null) protectedIds.Add(_focus);
            return protectedIds;
        }
    }

    // --------------------------------------------------------------------------------------- worker

    private void Run()
    {
        while (true)
        {
            (Job Job, int Index)? pick = null;
            List<string> finished;
            lock (_gate)
            {
                while (!_stop)
                {
                    pick = PickRunnableLocked();
                    if (pick is not null || _doneElsewhere.Count > 0) break;
                    Monitor.PulseAll(_gate); // wake WaitIdle
                    Monitor.Wait(_gate);
                }
                if (_stop)
                {
                    ReleaseLocksLocked();
                    Monitor.PulseAll(_gate);
                    return;
                }
                finished = _doneElsewhere;
                _doneElsewhere = new List<string>();
                if (pick is not null) _busy = true;
            }
            foreach (var id in finished)
            {
                _log.LogInformation("job {Track}: done by another program", id);
                Emit(new JobEvent(JobEventType.Done, id));
            }
            if (pick is null) continue;
            var (job, index) = pick.Value;
            try
            {
                Process(job, index);
            }
            catch (Exception ex) // last line of defence: never kill the worker
            {
                _log.LogError(ex, "unexpected job failure");
                Fail(job.TrackId, new InvalidOperationException("internal error"));
            }
            finally
            {
                lock (_gate)
                {
                    _busy = false;
                    Monitor.PulseAll(_gate);
                }
            }
        }
    }

    private void Process(Job job, int index)
    {
        var id = job.TrackId;
        bool complete;
        try
        {
            if (job.Plan is not { } plan)
            {
                Open(job); // the next pick is its first chunk
                return;
            }
            if (!_library.AcquireWriter(id))
            {
                StartFollowing(job); // another process is separating it
                return;
            }
            var separator = Separator(); // the first job after start loads the model; no model fails this track with the reason
            MatchDecoder(job);
            if (job.Prepared is null)
            {
                job.Prepared = separator.Prepare(job.Wav ?? throw new InvalidOperationException("the decoded audio was released"));
                job.Wav = null; // the normalized mix is what the separator reads from now on
            }
            if (!job.Begun)
            {
                job.Begun = true;
                _log.LogInformation("job {Track}: splitting, first chunk {Chunk} of {Chunks}", id, index, plan.NumChunks);
            }
            var (start, end) = plan.Bounds(index);
            int size = checked(separator.Sources.Count * 2 * (int)(end - start));
            var stems = ArrayPool<float>.Shared.Rent(size);
            try
            {
                separator.SeparateChunk(job.Prepared, plan, index, stems.AsSpan(0, size));
                lock (_gate)
                {
                    if (!IsCurrent(job)) return; // deleted, taken back or replaced while computing
                    _library.WriteChunk(id, index, stems.AsSpan(0, size));
                    complete = _library.IsComplete(id);
                    if (complete) DropLocked(id);
                }
            }
            finally
            {
                ArrayPool<float>.Shared.Return(stems);
            }
        }
        catch (TrackNotFoundException)
        {
            lock (_gate) if (IsCurrent(job)) DropLocked(id);
            NotifySplit(id);
            return;
        }
        catch (Exception e) when (e is WriterLockHeldException or WriterLockLostException)
        {
            StartFollowing(job); // someone took the track over underneath us
            return;
        }
        catch (Exception ex)
        {
            if (!IsCurrent(job)) return; // nobody wants it any more
            Fail(id, ex);
            return;
        }
        Emit(new JobEvent(JobEventType.ChunkReady, id, index));
        if (complete)
        {
            _log.LogInformation("job {Track}: done", id);
            Emit(new JobEvent(JobEventType.Done, id));
            TryEvict();
        }
    }

    private void TryEvict()
    {
        try
        {
            _library.Evict(Protected());
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "library eviction failed");
        }
    }
}
