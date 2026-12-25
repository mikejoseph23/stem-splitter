using System.Collections.Concurrent;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Jobs;
using StemSplitter.Core.Library;

namespace StemSplitter.Core.Tests;

/// <summary>Reads "seed=3 len=5000" from a file and makes that many samples; "bad" is not audio.</summary>
internal sealed class FakeDecoder : IAudioDecoder
{
    public ConcurrentQueue<string> Decoded { get; } = new();

    /// <summary>Sample i of channel c for a seed. Sample 0 of channel 0 carries the seed so the separator can tell tracks apart.</summary>
    public static float Sample(int seed, int channel, long i) =>
        i == 0 && channel == 0 ? seed / 1000f : (((seed * 3 + channel * 5 + i) % 200) - 100) / 250f;

    public static string Content(int seed, long length) => $"seed={seed} len={length}";

    public AudioBuffer Decode(string path, CancellationToken ct = default)
    {
        Decoded.Enqueue(path);
        var text = File.ReadAllText(path);
        if (text.StartsWith("bad", StringComparison.Ordinal)) throw new AudioDecodeException($"could not decode {Path.GetFileName(path)}: not audio");
        var parts = text.Split(' ');
        int seed = int.Parse(parts[0]["seed=".Length..]);
        long length = long.Parse(parts[1]["len=".Length..]);
        var wav = new AudioBuffer(2, length);
        for (int c = 0; c < 2; c++)
            for (long i = 0; i < length; i++)
                wav.Channel(c)[(int)i] = Sample(seed, c, i);
        return wav;
    }
}

/// <summary>A separator whose output is a function of the audio, that records every chunk it is asked for, and that can block or fail on demand.</summary>
internal sealed class FakeSeparator : ISeparator
{
    private Gate? _gate;

    public string Name => "htdemucs";
    public IReadOnlyList<string> Sources => LibraryKit.Sources;

    /// <summary>(seed, chunk index) in the order the worker asked for them.</summary>
    public ConcurrentQueue<(int Seed, int Index)> Calls { get; } = new();

    /// <summary>Runs in the worker, before the chunk is computed.</summary>
    public Action<int, int>? OnChunk { get; set; }

    public Func<int, int, bool>? FailOn { get; set; }

    public Gate Arm()
    {
        var gate = new Gate();
        _gate = gate;
        return gate;
    }

    public PreparedTrack Prepare(AudioBuffer wav) => new(wav, Mean: Math.Round(wav.Channel(0)[0] * 1000), Std: 1);

    public void SeparateChunk(PreparedTrack track, ChunkPlan plan, int index, Span<float> dest)
    {
        int seed = (int)track.Mean;
        Calls.Enqueue((seed, index));
        OnChunk?.Invoke(seed, index);
        var gate = Interlocked.Exchange(ref _gate, null);
        if (gate is not null)
        {
            gate.Entered.Set();
            if (!gate.Proceed.Wait(TimeSpan.FromSeconds(20))) throw new TimeoutException("the test never opened the gate");
        }
        if (FailOn?.Invoke(seed, index) == true) throw new InvalidOperationException($"boom in track {seed} chunk {index}");
        var (start, end) = plan.Bounds(index);
        int n = (int)(end - start);
        for (int s = 0; s < Sources.Count; s++)
            for (int c = 0; c < 2; c++)
                for (int i = 0; i < n; i++)
                    dest[(s * 2 + c) * n + i] = Expected(seed, s, c, start + i);
    }

    public static float Expected(int seed, int stem, int channel, long sample) =>
        FakeDecoder.Sample(seed, channel, sample) * (stem + 1) * 0.5f;

    public sealed class Gate
    {
        public ManualResetEventSlim Entered { get; } = new(false);
        public ManualResetEventSlim Proceed { get; } = new(false);

        public void WaitEntered()
        {
            if (!Entered.Wait(TimeSpan.FromSeconds(20))) throw new TimeoutException("the worker never reached the gate");
        }

        public void Open() => Proceed.Set();
    }
}

/// <summary>Collects job events and lets a test wait for them.</summary>
internal sealed class EventLog
{
    private readonly object _gate = new();
    private readonly List<JobEvent> _events = new();

    public void Add(JobEvent e)
    {
        lock (_gate)
        {
            _events.Add(e);
            Monitor.PulseAll(_gate);
        }
    }

    public IReadOnlyList<JobEvent> All
    {
        get { lock (_gate) return _events.ToList(); }
    }

    public IReadOnlyList<JobEvent> For(string trackId) => All.Where(e => e.TrackId == trackId).ToList();

    public IReadOnlyList<int> Chunks(string trackId) =>
        For(trackId).Where(e => e.Type == JobEventType.ChunkReady).Select(e => e.Index!.Value).ToList();

    public void WaitFor(Func<IReadOnlyList<JobEvent>, bool> condition, string what, int seconds = 20)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        lock (_gate)
        {
            while (!condition(_events))
            {
                var left = deadline - DateTime.UtcNow;
                if (left <= TimeSpan.Zero || !Monitor.Wait(_gate, left))
                    throw new TimeoutException($"timed out waiting for {what}; saw: {string.Join(", ", _events.Select(e => $"{e.Type}:{e.TrackId}:{e.Index}"))}");
            }
        }
    }

    public void WaitForDone(string trackId) => WaitFor(es => es.Any(e => e.Type == JobEventType.Done && e.TrackId == trackId), $"done for {trackId}");
}

/// <summary>A library, a fake decoder and separator and a job manager over a temp folder.</summary>
internal sealed class JobRig : IDisposable
{
    private readonly List<IDisposable> _disposables = new();

    public JobRig(int chunkSamples = 1000, string? root = null, TimeSpan? followPoll = null, StemLibraryOptions? library = null)
    {
        Temp = new TempDir("stem-jobs");
        Root = root ?? Temp.Combine("lib");
        Library = new StemLibrary(Root, library);
        Decoder = new FakeDecoder();
        Separator = new FakeSeparator();
        Manager = new JobManager(Library, Separator, Decoder, new JobManagerOptions { ChunkSamples = chunkSamples, FollowPoll = followPoll ?? TimeSpan.FromMilliseconds(20) });
        _disposables.Add(Manager.Subscribe(null, Log.Add));
    }

    public TempDir Temp { get; }
    public string Root { get; }
    public StemLibrary Library { get; }
    public FakeDecoder Decoder { get; }
    public FakeSeparator Separator { get; }
    public JobManager Manager { get; }
    public EventLog Log { get; } = new();

    public string Source(int seed, long length) =>
        LibraryKit.WriteSource(Temp.Path, $"track-{seed}-{length}.bin", FakeDecoder.Content(seed, length));

    public string IdOf(string source) => StemLibrary.TrackIdForFile(source, "htdemucs");

    public (int Seed, int Index)[] Order => Separator.Calls.ToArray();

    public void WaitIdle()
    {
        Assert.True(Manager.WaitIdle(TimeSpan.FromSeconds(30)), "the worker did not go idle");
        Assert.True(Manager.FlushEvents(TimeSpan.FromSeconds(10)), "events were not delivered");
    }

    public void Dispose()
    {
        foreach (var d in _disposables) d.Dispose();
        Manager.Dispose();
        Library.Dispose();
        Temp.Dispose();
    }
}
