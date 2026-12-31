using System.Collections.Concurrent;
using System.Globalization;

namespace StemSplitter.Core.Commands;

/// <summary>The commands that are running now and for how long, for the log: what a window that hangs may be waiting for.</summary>
public sealed class RunningCommands(TimeProvider? time = null)
{
    private const int Listed = 4;

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<long, (string Name, long Since)> _running = new();
    private long _last;

    /// <summary>Notes a command until the result is disposed.</summary>
    public IDisposable Note(string name)
    {
        long id = Interlocked.Increment(ref _last);
        _running[id] = (name, _time.GetTimestamp());
        return new Entry(this, id);
    }

    /// <summary>"player.play (7 s), devices.list (2 s)", the oldest first, or null for none.</summary>
    public override string? ToString()
    {
        var now = _running.OrderBy(r => r.Key).Take(Listed)
            .Select(r => string.Create(CultureInfo.InvariantCulture, $"{r.Value.Name} ({_time.GetElapsedTime(r.Value.Since).TotalSeconds:0} s)"));
        return string.Join(", ", now) is { Length: > 0 } text ? text : null;
    }

    private sealed class Entry(RunningCommands owner, long id) : IDisposable
    {
        public void Dispose() => owner._running.TryRemove(id, out _);
    }
}
