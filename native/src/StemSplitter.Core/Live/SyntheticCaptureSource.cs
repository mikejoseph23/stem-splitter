using StemSplitter.Core.Platform;
using StemSplitter.Core.Localization;

namespace StemSplitter.Core.Live;

/// <summary>What a <see cref="SyntheticCaptureSource"/> does when the audio runs out.</summary>
public enum SyntheticEnd
{
    /// <summary>Keep delivering silence at the same clock, as an app that stopped playing does.</summary>
    Silence,

    /// <summary>Deliver nothing more and raise <see cref="CaptureEventKind.SourceQuit"/> once.</summary>
    Stop,

    /// <summary>Start the audio again from the top.</summary>
    Loop,
}

/// <summary>Tuning for <see cref="SyntheticCaptureSource"/>.</summary>
public sealed record SyntheticCaptureOptions
{
    /// <summary>
    /// How far the simulated device clock runs from the injected clock, in parts per million: +100 delivers 100 ppm more
    /// frames per second than the nominal rate says, as a capture device whose crystal runs fast.
    /// </summary>
    public double DriftPpm { get; init; }

    /// <summary>Frames per device period: audio arrives in blocks of this size.</summary>
    public int PeriodFrames { get; init; } = 480;

    /// <summary>Each block arrives late by a random amount up to this (seeded, so a run repeats exactly).</summary>
    public TimeSpan Jitter { get; init; } = TimeSpan.Zero;

    /// <summary>Seed for the jitter.</summary>
    public int Seed { get; init; } = 1;

    /// <summary>What happens after the last frame.</summary>
    public SyntheticEnd AtEnd { get; init; } = SyntheticEnd.Silence;
}

/// <summary>
/// A capture stream that plays audio already in memory as if a device were capturing it: frames become readable at the
/// pace of a simulated device clock (with adjustable rate, drift and arrival jitter) measured on the injected
/// <see cref="IClock"/>. Tests drive it with a manual clock; <c>capture.start --simulate &lt;file&gt;</c> drives it with the
/// system clock.
/// </summary>
public sealed class SyntheticCaptureSource : ICaptureStream
{
    private readonly object _gate = new();
    private readonly float[] _audio;
    private readonly IClock _clock;
    private readonly SyntheticCaptureOptions _options;
    private readonly Random _random;
    private readonly int _channels;
    private readonly long _frames;

    private DateTimeOffset _started;
    private bool _running;
    private long _periodsArrived;          // blocks whose arrival time has passed
    private double _nextArrival = double.NaN; // seconds after start when block _periodsArrived arrives
    private long _delivered;               // frames handed out by Read
    private bool _quitRaised;

    /// <summary>Plays <paramref name="interleaved"/> (frames of <paramref name="format"/>'s channel count) at <paramref name="format"/>'s rate.</summary>
    public SyntheticCaptureSource(float[] interleaved, AudioFormat format, IClock clock, SyntheticCaptureOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(interleaved);
        if (format.SampleRate <= 0 || format.Channels <= 0) throw new ArgumentOutOfRangeException(nameof(format));
        if (interleaved.Length % format.Channels != 0) throw new ArgumentException("Expected whole frames.", nameof(interleaved));
        _audio = interleaved;
        Format = format;
        _clock = clock;
        _options = options ?? new SyntheticCaptureOptions();
        if (_options.PeriodFrames <= 0) throw new ArgumentOutOfRangeException(nameof(options), "PeriodFrames must be positive.");
        _random = new Random(_options.Seed);
        _channels = format.Channels;
        _frames = interleaved.Length / format.Channels;
    }

    /// <inheritdoc />
    public AudioFormat Format { get; }

    /// <summary>Frames in the audio.</summary>
    public long Frames => _frames;

    /// <summary>Frames handed out so far (including silence after the end).</summary>
    public long Delivered
    {
        get { lock (_gate) return _delivered; }
    }

    /// <summary>True once every frame of the audio has been handed out (never with <see cref="SyntheticEnd.Loop"/>).</summary>
    public bool ReachedEnd
    {
        get { lock (_gate) return _options.AtEnd != SyntheticEnd.Loop && _delivered >= _frames; }
    }

    /// <inheritdoc />
    public event Action<CaptureEvent>? Changed;

    /// <inheritdoc />
    public void Start()
    {
        lock (_gate)
        {
            if (_running) return;
            _running = true;
            _started = _clock.UtcNow;
            _periodsArrived = 0;
            _nextArrival = ArrivalOf(0);
        }
    }

    /// <inheritdoc />
    public void Stop()
    {
        lock (_gate) _running = false;
    }

    /// <inheritdoc />
    public int Read(Span<float> interleaved)
    {
        bool quit = false;
        int floats;
        lock (_gate)
        {
            if (!_running) return 0;
            double now = (_clock.UtcNow - _started).TotalSeconds;
            while (now >= _nextArrival)
            {
                _periodsArrived++;
                _nextArrival = Math.Max(_nextArrival, ArrivalOf(_periodsArrived));
            }
            long available = _periodsArrived * _options.PeriodFrames;
            if (_options.AtEnd == SyntheticEnd.Stop) available = Math.Min(available, _frames);
            long frames = Math.Min(available - _delivered, interleaved.Length / _channels);
            if (frames <= 0)
            {
                quit = _options.AtEnd == SyntheticEnd.Stop && _delivered >= _frames && !_quitRaised;
                _quitRaised |= quit;
                floats = 0;
            }
            else
            {
                for (long f = 0; f < frames; f++)
                {
                    long src = _delivered + f;
                    if (_options.AtEnd == SyntheticEnd.Loop) src %= _frames;
                    var dst = interleaved.Slice((int)(f * _channels), _channels);
                    if (src < _frames) _audio.AsSpan((int)(src * _channels), _channels).CopyTo(dst);
                    else dst.Clear();
                }
                _delivered += frames;
                floats = (int)(frames * _channels);
            }
        }
        if (quit) Changed?.Invoke(new CaptureEvent(CaptureEventKind.SourceQuit, CoreText.Get("Capture.SimulatedEnded")));
        return floats;
    }

    /// <inheritdoc />
    public void Dispose() => Stop();

    /// <summary>When block <paramref name="period"/> becomes readable: the end of its frames on the device clock, plus jitter.</summary>
    private double ArrivalOf(long period)
    {
        double rate = Format.SampleRate * (1 + _options.DriftPpm * 1e-6);
        double jitter = _options.Jitter > TimeSpan.Zero ? _random.NextDouble() * _options.Jitter.TotalSeconds : 0;
        return (period + 1) * (double)_options.PeriodFrames / rate + jitter;
    }
}
