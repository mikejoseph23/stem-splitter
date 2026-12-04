using StemSplitter.Core.Platform;
using StemSplitter.Platform.Mac.Capture;

namespace StemSplitter.Platform.Tests;

/// <summary>A process as the fake shim lists it.</summary>
internal sealed class FakeProc
{
    public uint Id;
    public int Pid;
    public bool Owned = true;
    public bool Output;
    public string App = "";
    public string Name = "";
}

/// <summary>
/// The capture shim without a Mac: a process list the test edits, taps that are lists of calls and a ring the test fills,
/// and permission answers the test sets. Single threaded unless a test says otherwise.
/// </summary>
internal sealed class FakeMacNative : IMacCaptureNative
{
    public Capability Availability { get; set; } = Capability.Yes;
    public List<FakeProc> Processes { get; } = new();
    public uint Self { get; set; }
    public string OutputName { get; set; } = "Speakers";
    public List<FakeTap> Taps { get; } = new();
    public PermissionState SystemAudio { get; set; } = PermissionState.Granted;
    public PermissionState Microphone { get; set; } = PermissionState.Granted;
    public PermissionState MicrophoneAfterRequest { get; set; } = PermissionState.Granted;
    public int Reaped { get; set; }
    public int ReapCalls { get; private set; }
    public Func<FakeTap, Exception?>? CreateFailure { get; set; }
    public double NextTapRate { get; set; } = 48000;
    public double OutputRate { get; set; } = 48000;

    /// <summary>The running apps (playing or not) the test sets.</summary>
    public List<MacRunningApp> Apps { get; } = new();

    /// <summary>Every watch made; the last one is the live one.</summary>
    public List<FakeWatch> Watches { get; } = new();

    public FakeWatch? LastWatch => Watches.Count == 0 ? null : Watches[^1];
    public Action<FakeTap>? OnStart { get; set; }

    public FakeTap? Last => Taps.Count == 0 ? null : Taps[^1];

    public FakeProc Add(uint id, int pid, string app, string name, bool output = true, bool owned = true)
    {
        var p = new FakeProc { Id = id, Pid = pid, App = app, Name = name, Output = output, Owned = owned };
        Processes.Add(p);
        return p;
    }

    public IReadOnlyList<MacProcess> ListProcesses() =>
        Processes.Select(p => new MacProcess(p.Id, p.Pid, p.Owned, p.Output, p.App, p.App, p.Name)).ToList();

    public uint SelfProcess() => Self;

    public IReadOnlyList<MacRunningApp> ListApps() => Apps.ToList();

    public double DefaultOutputRate() => OutputRate;

    public IMacWatch Watch()
    {
        var watch = new FakeWatch();
        Watches.Add(watch);
        return watch;
    }

    public string DefaultOutputName() => OutputName;

    public IMacTap CreateTap(bool global, IReadOnlyList<uint> processes, bool mute)
    {
        var tap = new FakeTap(this, global, processes, mute, NextTapRate);
        if (CreateFailure?.Invoke(tap) is { } failure) throw failure;
        Taps.Add(tap);
        return tap;
    }

    public PermissionState SystemAudioState() => SystemAudio;
    public PermissionState MicrophoneState() => Microphone;

    public PermissionState RequestMicrophone(TimeSpan timeout)
    {
        Microphone = MicrophoneAfterRequest;
        return Microphone;
    }

    public int ReapDeadTaps()
    {
        ReapCalls++;
        return Reaped;
    }

    public int PublicTapCount() => 0;
}

/// <summary>A watch whose events the test raises.</summary>
internal sealed class FakeWatch : IMacWatch
{
    private MacWatchEvents _pending;

    public List<int> Pids { get; private set; } = new();
    public bool Disposed { get; private set; }

    public void Raise(MacWatchEvents e) => _pending |= e;

    public void WatchExit(IReadOnlyList<int> pids) => Pids = pids.ToList();

    public MacWatchEvents Poll()
    {
        var e = _pending;
        _pending = MacWatchEvents.None;
        return e;
    }

    public void Dispose() => Disposed = true;
}

internal sealed class FakeTap : IMacTap
{
    private readonly FakeMacNative _owner;
    private readonly Queue<float> _ring = new();
    private readonly Queue<MacTapEvent> _events = new();
    private readonly object _gate = new();

    public FakeTap(FakeMacNative owner, bool global, IReadOnlyList<uint> processes, bool mute, double rate)
    {
        _owner = owner;
        Global = global;
        Processes = processes.ToList();
        Mute = mute;
        Rate = rate;
    }

    public bool Global { get; }
    public bool Mute { get; }
    public List<uint> Processes { get; private set; }
    public int SetProcessesCalls { get; private set; }
    public double Rate { get; }
    public bool Started { get; private set; }
    public bool Stopped { get; private set; }
    public bool Disposed { get; private set; }
    public Exception? StartFailure { get; set; }

    /// <summary>When set, <see cref="Start"/> blocks until this is signalled (the permission prompt is up).</summary>
    public ManualResetEventSlim? StartGate { get; set; }

    public MacTapStats CurrentStats { get; set; } = new(0, 0, 0, 0, 0, 0, 0, 0, false);

    public void Push(params float[] floats)
    {
        lock (_gate) foreach (var f in floats) _ring.Enqueue(f);
    }

    public void Raise(MacTapEvent e)
    {
        lock (_gate) _events.Enqueue(e);
    }

    public void Start()
    {
        _owner.OnStart?.Invoke(this);
        StartGate?.Wait(TimeSpan.FromSeconds(10));
        if (StartFailure is { } failure) throw failure;
        Started = true;
    }

    public void Stop() => Stopped = true;

    public int Read(Span<float> stereo)
    {
        lock (_gate)
        {
            int n = Math.Min(stereo.Length, _ring.Count) & ~1;
            for (int i = 0; i < n; i++) stereo[i] = _ring.Dequeue();
            return n;
        }
    }

    public void SetProcesses(IReadOnlyList<uint> processes)
    {
        SetProcessesCalls++;
        Processes = processes.ToList();
    }

    public bool TryPollEvent(out MacTapEvent e)
    {
        lock (_gate)
        {
            if (_events.Count == 0) { e = default; return false; }
            e = _events.Dequeue();
            return true;
        }
    }

    public MacTapStats Stats() => CurrentStats;

    public void Dispose() => Disposed = true;
}

/// <summary>A clock the test moves.</summary>
internal sealed class ManualTime : TimeProvider
{
    private long _ticks;

    public override long TimestampFrequency => 1000;

    public override long GetTimestamp() => Interlocked.Read(ref _ticks);

    public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, (long)(by.TotalSeconds * 1000));
}
