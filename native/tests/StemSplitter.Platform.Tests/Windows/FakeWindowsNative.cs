using StemSplitter.Core.Platform;
using StemSplitter.Platform.Windows.Capture;

namespace StemSplitter.Platform.Tests.Windows;

/// <summary>Windows' sessions, processes and volumes as plain lists the test changes.</summary>
internal sealed class FakeWindowsNative : IWindowsCaptureNative
{
    public Capability Availability { get; set; } = Capability.Yes;
    public List<WinSession> Sessions { get; } = [];
    public List<WinProcess> Processes { get; } = [];
    public Dictionary<uint, string> Paths { get; } = [];
    public Dictionary<uint, float> Volumes { get; } = [];
    public List<FakeLoopback> Opened { get; } = [];
    public List<(uint Pid, float Level)> VolumeChanges { get; } = [];
    public string? RefuseOpen { get; set; }

    /// <summary>Adds a process (and its session when <paramref name="playing"/> is not null).</summary>
    public void Add(uint pid, uint parent, string exe, bool? playing = null, string? path = null, float volume = 1f)
    {
        Processes.Add(new WinProcess(pid, parent, exe));
        Paths[pid] = path ?? $@"C:\Apps\{exe}";
        if (playing is { } p)
        {
            Sessions.Add(new WinSession(pid, p, false, p ? 0.5f : 0f));
            Volumes[pid] = volume;
        }
    }

    public void Quit(uint pid)
    {
        Processes.RemoveAll(p => p.Pid == pid);
        Sessions.RemoveAll(s => s.Pid == pid);
        Volumes.Remove(pid);
    }

    public IReadOnlyList<WinSession> ListSessions() => Sessions.ToList();

    public IReadOnlyList<WinProcess> ListProcesses() => Processes.ToList();

    public string? ExePath(uint pid) => Paths.TryGetValue(pid, out var p) && Processes.Any(x => x.Pid == pid) ? p : null;

    // Split by hand: on macOS a backslash is not a separator, and these are Windows paths.
    public string DisplayName(string exePath) => exePath[(exePath.LastIndexOf('\\') + 1)..].Replace(".exe", "") switch
    {
        "chrome" => "Google Chrome",
        var other => other,
    };

    public IWinLoopback Open(uint pid, bool exclude)
    {
        if (RefuseOpen is { } why) throw new InvalidOperationException(why);
        var loopback = new FakeLoopback(pid, exclude);
        Opened.Add(loopback);
        return loopback;
    }

    public float? AppVolume(uint pid) => Volumes.TryGetValue(pid, out var v) ? v : null;

    public int SetAppVolume(uint pid, float level)
    {
        if (!Volumes.ContainsKey(pid)) return 0;
        Volumes[pid] = level;
        VolumeChanges.Add((pid, level));
        return 1;
    }
}

/// <summary>A loopback whose ring, counters and events the test sets.</summary>
internal sealed class FakeLoopback(uint pid, bool exclude) : IWinLoopback
{
    public uint Pid { get; } = pid;
    public bool Exclude { get; } = exclude;
    public bool Started, Stopped, Disposed;
    public float Gain = 1f;
    public Queue<float> Ring { get; } = new();
    public WinLoopbackStats CurrentStats;
    public WinLoopbackEvents PendingEvents;

    public void Start() => Started = true;

    public void Stop() => Stopped = true;

    public int Read(Span<float> stereo)
    {
        int n = 0;
        while (n < stereo.Length && Ring.Count > 0) stereo[n++] = Ring.Dequeue();
        return n;
    }

    public void SetGain(float gain, TimeSpan settle) => Gain = gain;

    public WinLoopbackStats Stats() => CurrentStats;

    public WinLoopbackEvents PollEvents()
    {
        var e = PendingEvents;
        PendingEvents = WinLoopbackEvents.None;
        return e;
    }

    public void Dispose() => Disposed = true;
}
