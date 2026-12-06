using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Library;

namespace StemSplitter.Core.Tempo;

/// <summary>Detects a track's beat grid from its separated drums (or the mix, where they fail), as the separation goes.</summary>
public interface ITempoDetector
{
    /// <summary>
    /// Starts detecting the grid of <paramref name="track"/>. <paramref name="onGrid"/> is called on the detector's own
    /// thread with each new grid (after the first chunks with a beat in them, and again as more are separated); it must not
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
/// library, extends the onset envelope (<see cref="OnsetEnvelope"/>) and analyses all of it (<see cref="TempoAnalyzer"/>).
/// Where the drums fail over a stretch (or the track has no stem named <c>drums</c>), it also reads the mix of the
/// stems other than drums and vocals there, and tracks that. Nothing runs on the audio or feeder threads, and the work
/// per chunk is a few tens of milliseconds, so separation is not slowed. A track with neither drums nor other
/// instrument stems gets no grid, and so does one whose analysis finds nothing.
/// </summary>
public sealed class TempoDetector : ITempoDetector
{
    /// <summary>The stem the grid is detected from.</summary>
    public const string DrumsStem = "drums";

    /// <summary>The stem left out of the mix the fallback tracks (with the drums).</summary>
    public const string VocalsStem = "vocals";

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
        private readonly StemLibrary _library;
        private readonly TrackInfo _track;
        private readonly Action<BeatGrid> _onGrid;
        private readonly ILogger _log;
        private readonly OnsetFraming _framing;
        private readonly Source? _drums;
        private readonly Source? _mix;

        private readonly object _gate = new();
        private readonly bool[] _ready;          // as last handed over (guarded by _gate)
        private bool _pending;
        private bool _disposed;
        private readonly ManualResetEventSlim _idle = new(true);
        private readonly SemaphoreSlim _wake = new(0);

        // Worker state.
        private readonly bool[] _have;           // chunks the worker has seen as ready
        private TempoAnalyzer? _analyzer;
        private float[] _chunkBuffer = [];
        private bool _reported;

        public Session(StemLibrary library, TrackInfo track, Action<BeatGrid> onGrid, ILogger log)
        {
            _library = library;
            _track = track;
            _onGrid = onGrid;
            _log = log;
            _framing = new OnsetFraming(track.SampleRate);
            _ready = new bool[track.NumChunks];
            _have = new bool[track.NumChunks];
            var drums = new List<int>();
            var mix = new List<int>();
            for (int i = 0; i < track.Sources.Count; i++)
            {
                if (string.Equals(track.Sources[i], DrumsStem, StringComparison.OrdinalIgnoreCase)) drums.Add(i);
                else if (!string.Equals(track.Sources[i], VocalsStem, StringComparison.OrdinalIgnoreCase)) mix.Add(i);
            }
            if (track.NumSamples <= 0) return; // nothing to detect from
            int frames = _framing.FrameCount(track.NumSamples);
            if (drums.Count > 0) _drums = new Source(drums.Take(1).ToArray(), frames, _framing);
            if (mix.Count > 0) _mix = new Source(mix.ToArray(), frames, _framing);
            if (_drums is null && _mix is null) return;

            var worker = new Thread(Run) { Name = "stem-tempo", IsBackground = true, Priority = ThreadPriority.BelowNormal };
            worker.Start();
        }

        private bool Active => _drums is not null || _mix is not null;

        public void ChunksReady(IReadOnlyList<bool> ready)
        {
            if (!Active) return;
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
                    if (Step(ready) is { } grid && (_reported || grid.Beats.Count > 0))
                    {
                        lock (_gate) if (_disposed) break;
                        _reported = true;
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
                _drums?.Clear();
                _mix?.Clear();
            }
        }

        /// <summary>Extends the envelopes over the newly separated audio and analyses it again; null when nothing new could be read.</summary>
        private BeatGrid? Step(bool[] ready)
        {
            _analyzer ??= new TempoAnalyzer(_framing, _framing.FrameCount(_track.NumSamples));
            for (int i = 0; i < ready.Length; i++) if (ready[i]) _have[i] = true;

            bool added = _drums is not null && Extend(_drums, null);
            if (_drums is not null && !added) return null;
            bool mixAdded = false;
            var grid = _analyzer.Analyze(_drums?.Track, need =>
            {
                if (_mix is null) return null;
                mixAdded |= Extend(_mix, need);
                return _mix.Track;
            });
            return added || mixAdded ? grid : null;
        }

        /// <summary>Computes the frames of <paramref name="source"/> not yet known (of those <paramref name="need"/> marks, when given) in the separated chunks.</summary>
        private bool Extend(Source source, bool[]? need)
        {
            bool added = false;
            int c = 0;
            while (c < _have.Length)
            {
                if (!_have[c]) { c++; continue; }
                int c0 = c;
                while (c < _have.Length && _have[c]) c++;
                added |= ComputeRun(source, need, c0, c);
            }
            return added;
        }

        /// <summary>Computes the frames not yet known whose windows lie inside chunks <paramref name="c0"/> to <paramref name="c1"/> (separated).</summary>
        private bool ComputeRun(Source source, bool[]? need, int c0, int c1)
        {
            int d = _framing.Decimation, hop = _framing.Hop, half = _framing.WindowSize / 2;
            var known = source.Track.Known;
            int frames = known.Length;
            long s0 = (long)c0 * _track.ChunkSamples;
            long s1 = Math.Min((long)c1 * _track.ChunkSamples, _track.NumSamples);
            int tMin = c0 == 0 ? 0 : (int)Math.Ceiling((s0 / (double)d + half + hop) / hop);
            int tMax = c1 == _track.NumChunks ? frames - 1 : (int)Math.Floor((s1 / (double)d - half) / hop);
            tMax = Math.Min(tMax, frames - 1);
            bool added = false;
            int t = Math.Max(0, tMin);
            while (t <= tMax)
            {
                if (known[t] || (need is not null && !need[t])) { t++; continue; }
                int from = t;
                while (t <= tMax && !known[t] && (need is null || need[t]) && t - from < MaxPieceFrames) t++;
                if (!ComputePiece(source, from, t)) return added;
                added = true;
            }
            return added;
        }

        private bool ComputePiece(Source source, int from, int to)
        {
            var (start, length) = source.Envelope.Span(from, to);
            int d = _framing.Decimation;
            var raw = new float[length * d];
            if (!ReadMono(source, start * d, raw)) return false;
            var samples = new float[length];
            for (int j = 0; j < length; j++)
            {
                double sum = 0;
                for (int k = 0; k < d; k++) sum += raw[j * d + k];
                samples[j] = (float)(sum / d);
            }
            var track = source.Track;
            source.Envelope.Compute(samples, from, to, track.Flux.AsSpan(from, to - from), track.LowFlux.AsSpan(from, to - from), track.Level.AsSpan(from, to - from));
            for (int i = from; i < to; i++) track.Known[i] = true;
            return true;
        }

        /// <summary>Fills <paramref name="dest"/> with the source's stems (summed, channels averaged) from source sample <paramref name="first"/>; zeros outside the track.</summary>
        private bool ReadMono(Source source, long first, float[] dest)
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
                var mono = Mono(source, chunk);
                if (mono is null) return false;
                int offset = (int)(s - (long)chunk * cs);
                int n = (int)Math.Min(dest.Length - i, mono.Length - offset);
                Array.Copy(mono, offset, dest, i, n);
                i += n;
            }
            return true;
        }

        private float[]? Mono(Source source, int chunk)
        {
            if (source.Cached(chunk) is { } cached) return cached;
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
            foreach (int stem in source.Stems)
            {
                for (int ch = 0; ch < channels; ch++)
                {
                    int run = (stem * channels + ch) * n;
                    for (int k = 0; k < n; k++) mono[k] += _chunkBuffer[run + k] / channels;
                }
            }
            source.Keep(chunk, mono);
            return mono;
        }
    }

    /// <summary>One source the session analyses (the drums, or the mix): its stems, its envelope, and the last few chunks folded to mono.</summary>
    private sealed class Source(int[] stems, int frames, OnsetFraming framing)
    {
        private const int CachedChunks = 3;
        private readonly Dictionary<int, float[]> _mono = new();
        private readonly Queue<int> _order = new();

        public int[] Stems { get; } = stems;
        public OnsetTrack Track { get; } = new(frames);
        public OnsetEnvelope Envelope { get; } = new(framing);

        public float[]? Cached(int chunk) => _mono.TryGetValue(chunk, out var mono) ? mono : null;

        public void Keep(int chunk, float[] mono)
        {
            _mono[chunk] = mono;
            _order.Enqueue(chunk);
            while (_order.Count > CachedChunks) _mono.Remove(_order.Dequeue());
        }

        public void Clear() => _mono.Clear();
    }

    private const int MaxPieceFrames = 4000;   // frames computed per read (about 20 s of audio)
}
