using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Library;

namespace StemSplitter.Core.Tempo;

/// <summary>Detects a track's beat grid from its separated drums, as the separation goes.</summary>
public interface ITempoDetector
{
    /// <summary>
    /// Starts detecting the grid of <paramref name="track"/>. <paramref name="onGrid"/> is called on the detector's own
    /// thread with each new grid (after the first chunks with drums, and again as more are separated); it must not
    /// block on the caller of <see cref="ITempoSession.ChunksReady"/> or <see cref="IDisposable.Dispose"/>.
    /// </summary>
    ITempoSession Open(TrackInfo track, Action<BeatGrid> onGrid);
}

/// <summary>One track's detection. Dispose it when the track closes; a grid is never reported after that.</summary>
public interface ITempoSession : IDisposable
{
    /// <summary>Which chunks are separated now (the session reads the new ones). Never blocks.</summary>
    void ChunksReady(IReadOnlyList<bool> ready);

    /// <summary>Waits until everything handed over so far has been analysed (tests).</summary>
    bool WaitIdle(TimeSpan timeout);
}

/// <summary>
/// The detector: per track, a below-normal priority thread reads each newly separated chunk's drums stem from the
/// library, extends the onset envelope (<see cref="OnsetEnvelope"/>) and runs the <see cref="BeatTracker"/> over all of it.
/// Nothing runs on the audio or feeder threads, and the work per chunk is a few tens of milliseconds, so separation is
/// not slowed. A track without a stem named <c>drums</c> gets no grid.
/// </summary>
public sealed class TempoDetector : ITempoDetector
{
    /// <summary>The stem the grid is detected from.</summary>
    public const string DrumsStem = "drums";

    private readonly StemLibrary _library;
    private readonly ILogger _log;

    /// <summary>A detector reading from <paramref name="library"/>.</summary>
    public TempoDetector(StemLibrary library, ILogger<TempoDetector>? logger = null)
    {
        _library = library;
        _log = logger ?? NullLogger<TempoDetector>.Instance;
    }

    /// <inheritdoc />
    public ITempoSession Open(TrackInfo track, Action<BeatGrid> onGrid) => new Session(_library, track, onGrid, _log);

    private sealed class Session : ITempoSession
    {
        private const int MaxPieceFrames = 4000;   // frames computed per read (about 20 s of audio)
        private const int CachedChunks = 3;

        private readonly StemLibrary _library;
        private readonly TrackInfo _track;
        private readonly Action<BeatGrid> _onGrid;
        private readonly ILogger _log;
        private readonly int _drums;
        private readonly OnsetFraming _framing;

        private readonly object _gate = new();
        private readonly bool[] _ready;          // as last handed over (guarded by _gate)
        private bool _pending;
        private bool _disposed;
        private readonly ManualResetEventSlim _idle = new(true);
        private readonly SemaphoreSlim _wake = new(0);

        // Worker state.
        private readonly bool[] _have;           // chunks the worker has seen as ready
        private float[] _flux = [];
        private float[] _lowFlux = [];
        private float[] _level = [];
        private bool[] _known = [];
        private OnsetEnvelope? _envelope;
        private BeatTracker? _tracker;
        private readonly Dictionary<int, float[]> _mono = new();
        private readonly Queue<int> _monoOrder = new();
        private float[] _chunkBuffer = [];

        public Session(StemLibrary library, TrackInfo track, Action<BeatGrid> onGrid, ILogger log)
        {
            _library = library;
            _track = track;
            _onGrid = onGrid;
            _log = log;
            _framing = new OnsetFraming(track.SampleRate);
            _ready = new bool[track.NumChunks];
            _have = new bool[track.NumChunks];
            _drums = -1;
            for (int i = 0; i < track.Sources.Count; i++)
                if (string.Equals(track.Sources[i], DrumsStem, StringComparison.OrdinalIgnoreCase)) _drums = i;
            if (_drums < 0 || track.NumSamples <= 0) return; // nothing to detect from

            var worker = new Thread(Run) { Name = "stem-tempo", IsBackground = true, Priority = ThreadPriority.BelowNormal };
            worker.Start();
        }

        public void ChunksReady(IReadOnlyList<bool> ready)
        {
            if (_drums < 0) return;
            lock (_gate)
            {
                if (_disposed) return;
                bool changed = false;
                for (int i = 0; i < _ready.Length && i < ready.Count; i++)
                {
                    if (ready[i] && !_ready[i])
                    {
                        _ready[i] = true;
                        changed = true;
                    }
                }
                if (!changed) return;
                _pending = true;
                _idle.Reset();
            }
            _wake.Release();
        }

        public bool WaitIdle(TimeSpan timeout) => _idle.Wait(timeout);

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
            }
            // Never joins the worker: it may be waiting to hand a grid to a caller that holds a lock around this call.
            try { _wake.Release(); }
            catch (ObjectDisposedException) { /* already gone */ }
        }

        private void Run()
        {
            try
            {
                while (true)
                {
                    _wake.Wait();
                    bool[] ready;
                    lock (_gate)
                    {
                        if (_disposed) break;
                        if (!_pending) continue;
                        _pending = false;
                        ready = (bool[])_ready.Clone();
                    }
                    if (Step(ready) is { } grid)
                    {
                        lock (_gate) if (_disposed) break;
                        _onGrid(grid);
                    }
                    lock (_gate) if (!_pending) _idle.Set();
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "tempo detection stopped for {Track}", _track.Id);
            }
            finally
            {
                lock (_gate) _disposed = true; // a stopped session takes no more work
                _idle.Set();
                _mono.Clear();
            }
        }

        /// <summary>Extends the envelope over the newly separated audio and analyses it again; null when nothing new could be read.</summary>
        private BeatGrid? Step(bool[] ready)
        {
            if (_envelope is null)
            {
                int frames = _framing.FrameCount(_track.NumSamples);
                _flux = new float[frames];
                _lowFlux = new float[frames];
                _level = new float[frames];
                _known = new bool[frames];
                _envelope = new OnsetEnvelope(_framing);
                _tracker = new BeatTracker(_framing.FrameRate);
            }
            for (int i = 0; i < ready.Length; i++) if (ready[i]) _have[i] = true;

            bool added = false;
            int c = 0;
            while (c < _have.Length)
            {
                if (!_have[c]) { c++; continue; }
                int c0 = c;
                while (c < _have.Length && _have[c]) c++;
                added |= ComputeRun(c0, c);
            }
            if (!added) return null;
            var estimate = _tracker!.Analyze(_flux, _lowFlux, _level, _known);
            return BeatGrid.From(estimate, _framing);
        }

        /// <summary>Computes the frames not yet known whose windows lie inside chunks <paramref name="c0"/> to <paramref name="c1"/> (separated).</summary>
        private bool ComputeRun(int c0, int c1)
        {
            int d = _framing.Decimation, hop = _framing.Hop, half = _framing.WindowSize / 2;
            int frames = _flux.Length;
            long s0 = (long)c0 * _track.ChunkSamples;
            long s1 = Math.Min((long)c1 * _track.ChunkSamples, _track.NumSamples);
            int tMin = c0 == 0 ? 0 : (int)Math.Ceiling((s0 / (double)d + half + hop) / hop);
            int tMax = c1 == _track.NumChunks ? frames - 1 : (int)Math.Floor((s1 / (double)d - half) / hop);
            tMax = Math.Min(tMax, frames - 1);
            bool added = false;
            int t = Math.Max(0, tMin);
            while (t <= tMax)
            {
                if (_known[t]) { t++; continue; }
                int from = t;
                while (t <= tMax && !_known[t] && t - from < MaxPieceFrames) t++;
                if (!ComputePiece(from, t)) return added;
                added = true;
            }
            return added;
        }

        private bool ComputePiece(int from, int to)
        {
            var (start, length) = _envelope!.Span(from, to);
            int d = _framing.Decimation;
            var source = new float[length * d];
            if (!ReadMono(start * d, source)) return false;
            var samples = new float[length];
            for (int j = 0; j < length; j++)
            {
                double sum = 0;
                for (int k = 0; k < d; k++) sum += source[j * d + k];
                samples[j] = (float)(sum / d);
            }
            _envelope.Compute(samples, from, to, _flux.AsSpan(from, to - from), _lowFlux.AsSpan(from, to - from), _level.AsSpan(from, to - from));
            for (int i = from; i < to; i++) _known[i] = true;
            return true;
        }

        /// <summary>Fills <paramref name="dest"/> with the drums (channels averaged) from source sample <paramref name="first"/>; zeros outside the track.</summary>
        private bool ReadMono(long first, float[] dest)
        {
            int cs = _track.ChunkSamples;
            long i = 0;
            while (i < dest.Length)
            {
                long s = first + i;
                if (s < 0 || s >= _track.NumSamples)
                {
                    long until = s < 0 ? Math.Min(dest.Length, i - s) : dest.Length;
                    Array.Clear(dest, (int)i, (int)(until - i));
                    i = until;
                    continue;
                }
                int chunk = (int)(s / cs);
                var mono = Mono(chunk);
                if (mono is null) return false;
                int offset = (int)(s - (long)chunk * cs);
                int n = (int)Math.Min(dest.Length - i, mono.Length - offset);
                Array.Copy(mono, offset, dest, i, n);
                i += n;
            }
            return true;
        }

        private float[]? Mono(int chunk)
        {
            if (_mono.TryGetValue(chunk, out var cached)) return cached;
            int n = _library.ChunkLength(_track.Id, chunk);
            int channels = Math.Max(1, _track.Channels);
            int need = _track.Sources.Count * channels * n;
            if (_chunkBuffer.Length < need) _chunkBuffer = new float[need];
            try
            {
                _library.ReadChunk(_track.Id, chunk, _chunkBuffer.AsSpan(0, need));
            }
            catch (ChunkNotReadyException)
            {
                // Another process's flag was not what it seemed: wait for the chunk to be reported again.
                _have[chunk] = false;
                lock (_gate) _ready[chunk] = false;
                return null;
            }
            var mono = new float[n];
            for (int ch = 0; ch < channels; ch++)
            {
                int run = (_drums * channels + ch) * n;
                for (int k = 0; k < n; k++) mono[k] += _chunkBuffer[run + k] / channels;
            }
            _mono[chunk] = mono;
            _monoOrder.Enqueue(chunk);
            while (_monoOrder.Count > CachedChunks) _mono.Remove(_monoOrder.Dequeue());
            return mono;
        }
    }
}
