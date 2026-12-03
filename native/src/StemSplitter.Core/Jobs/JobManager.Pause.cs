using Microsoft.Extensions.Logging;
using StemSplitter.Core.Localization;

namespace StemSplitter.Core.Jobs;

public sealed partial class JobManager
{
    /// <summary>How long <see cref="Pause"/> waits for the chunk in flight when no timeout is given.</summary>
    public static readonly TimeSpan DefaultPauseTimeout = TimeSpan.FromSeconds(30);

    /// <inheritdoc />
    public bool IsPaused
    {
        get { lock (_gate) return _pauses > 0; }
    }

    /// <inheritdoc />
    public IDisposable Pause(TimeSpan? timeout = null)
    {
        var limit = DateTime.UtcNow + (timeout ?? DefaultPauseTimeout);
        lock (_gate)
        {
            _pauses++;
            Monitor.PulseAll(_gate);
            // The worker finishes and commits the chunk it is on, then picks nothing. Waiting here is what keeps that
            // chunk's model time out of the caller's window budget.
            while (_busy && !_stop)
            {
                var left = limit - DateTime.UtcNow;
                if (left <= TimeSpan.Zero || !Monitor.Wait(_gate, left))
                {
                    if (!_busy || _stop) break;
                    _pauses--;
                    Monitor.PulseAll(_gate);
                    throw new TimeoutException(CoreText.Get("Live.SeparationDidNotStop"));
                }
            }
        }
        _log.LogDebug("separation paused");
        return new PauseLease(this);
    }

    private void EndPause()
    {
        lock (_gate)
        {
            if (_pauses > 0) _pauses--;
            Monitor.PulseAll(_gate); // the worker looks again
        }
        _log.LogDebug("separation resumed");
    }

    private sealed class PauseLease : IDisposable
    {
        private JobManager? _owner;

        public PauseLease(JobManager owner) => _owner = owner;

        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.EndPause();
    }
}
