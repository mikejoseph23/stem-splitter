using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace StemSplitter.Core.Live;

/// <summary>Tuning for <see cref="DriftController"/>.</summary>
public sealed record DriftOptions
{
    /// <summary>How far the fill level may wander from where it settled before it is corrected.</summary>
    public double ThresholdSeconds { get; init; } = 0.1;

    /// <summary>A correction ends once the fill level is back within this of where it settled.</summary>
    public double DoneSeconds { get; init; } = 0.01;

    /// <summary>Output time after (re)starting at the live edge before the settled fill level is taken.</summary>
    public double SettleSeconds { get; init; } = 2.0;

    /// <summary>The fill level is averaged over this much output time before it is judged.</summary>
    public double AverageSeconds { get; init; } = 1.0;

    /// <summary>A correction aims to bring the fill level back over about this long.</summary>
    public double CatchUpSeconds { get; init; } = 10.0;

    /// <summary>The largest ratio change ever applied, in parts per million.</summary>
    public double MaxPpm { get; init; } = 2000;
}

/// <summary>
/// Keeps a capture clock and a different output clock together. The queue between them (samples captured but not yet
/// played) should hold steady at the live delay; when its fill level wanders more than 100 ms from where it settled,
/// the capture resampler's ratio is changed by a few parts per million to bring it back, and the drift seen since the
/// last correction is learned so the next one comes later or not at all. Every correction is logged.
/// </summary>
/// <remarks>Driven from one thread (the player's feeder); the result is read by the capture pump.</remarks>
public sealed class DriftController
{
    private readonly int _sampleRate;
    private readonly DriftOptions _options;
    private readonly ILogger _log;

    private long _startPlayhead;
    private bool _started;
    private double _baseline = double.NaN;

    private long _windowStart;
    private double _windowSum;
    private long _windowCount;

    private bool _correcting;
    private double _trim;                 // learned: the ratio change that cancels the drift
    private double _catchUp;              // temporary: brings the fill level back
    private long _sinceP;                 // playhead at the last correction (or settle)
    private double _sinceError;           // fill error then
    private double _adjust = 1.0;

    /// <summary>Builds a controller for a stream at <paramref name="sampleRate"/>.</summary>
    public DriftController(int sampleRate, DriftOptions? options = null, ILogger? logger = null)
    {
        _sampleRate = sampleRate;
        _options = options ?? new DriftOptions();
        _log = logger ?? NullLogger.Instance;
    }

    /// <summary>The ratio adjustment the capture resampler should use (1 is none).</summary>
    public double Adjust => Volatile.Read(ref _adjust);

    /// <summary>The drift learned so far, as the ratio change that cancels it, in parts per million (no catch-up push).</summary>
    public double LearnedPpm => _trim * 1e6;

    /// <summary>Corrections made so far.</summary>
    public int Corrections { get; private set; }

    /// <summary>The fill level's settled value in samples, or NaN before it settled.</summary>
    public double Baseline => _baseline;

    /// <summary>The last averaged distance of the fill level from where it settled, in seconds (0 before it settled).</summary>
    public double FillErrorSeconds { get; private set; }

    /// <summary>The largest averaged distance from the settled level seen so far, in seconds.</summary>
    public double WorstFillErrorSeconds { get; private set; }

    /// <summary>
    /// Playback (re)started at the live edge: the fill level settles again. What was learned about the drift is kept.
    /// </summary>
    public void Restart(long playhead)
    {
        _started = true;
        _startPlayhead = playhead;
        _baseline = double.NaN;
        _windowStart = playhead;
        _windowSum = 0;
        _windowCount = 0;
        _correcting = false;
        _catchUp = 0;
        SetAdjust(1 + _trim);
    }

    /// <summary>
    /// One look at the queue: <paramref name="captured"/> samples have arrived and the output has played up to
    /// <paramref name="playhead"/>. Returns the ratio adjustment to use from now on.
    /// </summary>
    public double Observe(long captured, long playhead)
    {
        if (!_started) Restart(playhead);
        double fill = captured - playhead;
        _windowSum += fill;
        _windowCount++;
        if (playhead - _windowStart < _options.AverageSeconds * _sampleRate) return Adjust;

        double average = _windowSum / _windowCount;
        _windowStart = playhead;
        _windowSum = 0;
        _windowCount = 0;

        if (double.IsNaN(_baseline))
        {
            if (playhead - _startPlayhead < _options.SettleSeconds * _sampleRate) return Adjust;
            _baseline = average;
            _sinceP = playhead;
            _sinceError = 0;
            _log.LogInformation("live queue settled at {Fill:0.000} s", average / _sampleRate);
            return Adjust;
        }

        double error = average - _baseline;
        FillErrorSeconds = error / _sampleRate;
        WorstFillErrorSeconds = Math.Max(WorstFillErrorSeconds, Math.Abs(FillErrorSeconds));

        if (_correcting)
        {
            if (Math.Abs(error) <= _options.DoneSeconds * _sampleRate || Math.Sign(error) == Math.Sign(_catchUp))
            {
                _correcting = false;
                _catchUp = 0;
                _sinceP = playhead;
                _sinceError = error;
                SetAdjust(1 + _trim);
            }
            return Adjust;
        }

        if (Math.Abs(error) <= _options.ThresholdSeconds * _sampleRate) return Adjust;

        // The fill level moved (error − _sinceError) over (playhead − _sinceP) output samples with _trim applied: that
        // is the drift left over. Learn it, then add a temporary push back towards the settled level.
        double elapsed = Math.Max(1, playhead - _sinceP);
        double residual = (error - _sinceError) / elapsed;
        double max = _options.MaxPpm * 1e-6;
        _trim = Math.Clamp(_trim - residual, -max, max);
        _catchUp = -error / (_options.CatchUpSeconds * _sampleRate);
        _correcting = true;
        Corrections++;
        SetAdjust(1 + Math.Clamp(_trim + _catchUp, -max, max));
        _log.LogInformation(
            "live drift correction {Count}: the queue is {Error:+0;-0} ms off its settled level; capture ratio now {Ppm:+0.0;-0.0} ppm (drift estimate {Trim:+0.0;-0.0} ppm)",
            Corrections, error * 1000.0 / _sampleRate, (Adjust - 1) * 1e6, _trim * 1e6);
        return Adjust;
    }

    private void SetAdjust(double value) => Volatile.Write(ref _adjust, value);
}
