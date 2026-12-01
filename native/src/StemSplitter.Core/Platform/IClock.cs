namespace StemSplitter.Core.Platform;

/// <summary>Wall-clock time, injected so tests control it. Everything saved uses UTC.</summary>
public interface IClock
{
    /// <summary>The current instant in UTC.</summary>
    DateTimeOffset UtcNow { get; }
}

/// <summary>The real clock.</summary>
public sealed class SystemClock : IClock
{
    /// <inheritdoc />
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

/// <summary>A clock that only moves when a test says so. Also drives <see cref="FakeAudioEngine"/>.</summary>
public sealed class ManualClock : IClock
{
    private readonly object _gate = new();
    private DateTimeOffset _now;

    /// <summary>Starts at the given instant (default 2026-01-01T00:00:00Z).</summary>
    public ManualClock(DateTimeOffset? start = null) =>
        _now = start ?? new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <inheritdoc />
    public DateTimeOffset UtcNow
    {
        get { lock (_gate) { return _now; } }
    }

    /// <summary>Moves time forward. Negative values are rejected.</summary>
    public void Advance(TimeSpan by)
    {
        if (by < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(by), "Time only moves forward.");
        lock (_gate) { _now += by; }
    }
}
