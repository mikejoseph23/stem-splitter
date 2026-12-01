using System.Collections.Concurrent;
using System.Diagnostics;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Jobs;
using StemSplitter.Core.Library;

namespace StemSplitter.Conformance;

/// <summary>A decoder that counts how often it was used.</summary>
internal sealed class CountingDecoder(IAudioDecoder inner) : IAudioDecoder
{
    private int _count;

    public int Count => Volatile.Read(ref _count);

    public AudioBuffer Decode(string path, CancellationToken ct = default)
    {
        Interlocked.Increment(ref _count);
        return inner.Decode(path, ct);
    }
}

/// <summary>A separator that counts the chunks it was asked for and keeps their indexes.</summary>
internal sealed class CountingSeparator(ISeparator inner) : ISeparator
{
    private readonly ConcurrentQueue<int> _chunks = new();

    public int Count => _chunks.Count;

    public IReadOnlyList<int> Chunks => _chunks.ToArray();

    public string Name => inner.Name;

    public IReadOnlyList<string> Sources => inner.Sources;

    public PreparedTrack Prepare(AudioBuffer wav) => inner.Prepare(wav);

    public void SeparateChunk(PreparedTrack track, ChunkPlan plan, int index, Span<float> dest)
    {
        _chunks.Enqueue(index);
        inner.SeparateChunk(track, plan, index, dest);
    }
}

/// <summary>What a split through the job manager took.</summary>
internal sealed record SplitRun(TrackInfo Info, double SubmitSeconds, double FirstChunkSeconds, double TotalSeconds, IReadOnlyList<JobEvent> Events)
{
    public double AudioSeconds => Info.Duration;

    public double Realtime => AudioSeconds / TotalSeconds;
}

internal static class Runs
{
    /// <summary>Submits a file to a fresh job manager and waits for it to finish. Time zero is the call to <c>Submit</c> (decode included).</summary>
    public static SplitRun Split(StemLibrary library, ISeparator separator, IAudioDecoder decoder, string file, int timeoutSeconds = 900)
    {
        using var manager = new JobManager(library, separator, decoder);
        var events = new ConcurrentQueue<JobEvent>();
        var clock = Stopwatch.StartNew();
        double first = double.NaN;
        var done = new ManualResetEventSlim(false);
        using var subscription = manager.Subscribe(null, e =>
        {
            events.Enqueue(e);
            if (e.Type == JobEventType.ChunkReady && double.IsNaN(first)) first = clock.Elapsed.TotalSeconds;
            if (e.Type is JobEventType.Done or JobEventType.Error) done.Set();
        });
        manager.Start();
        var info = manager.Submit(file);
        double submitted = clock.Elapsed.TotalSeconds;
        if (!info.Complete)
            Assert.True(done.Wait(TimeSpan.FromSeconds(timeoutSeconds)), $"{file} was not separated within {timeoutSeconds}s");
        double total = clock.Elapsed.TotalSeconds;
        var error = events.FirstOrDefault(e => e.Type == JobEventType.Error);
        Assert.True(error is null, "separation failed: " + error?.Message);
        manager.Stop(TimeSpan.FromSeconds(30));
        return new SplitRun(library.Info(info.Id), submitted, double.IsNaN(first) ? total : first, total, events.ToArray());
    }

    /// <summary>Resumes a track the other language started and waits for it to finish.</summary>
    public static SplitRun Resume(StemLibrary library, ISeparator separator, IAudioDecoder decoder, string trackId, int timeoutSeconds = 900)
    {
        using var manager = new JobManager(library, separator, decoder);
        var events = new ConcurrentQueue<JobEvent>();
        var clock = Stopwatch.StartNew();
        var done = new ManualResetEventSlim(false);
        using var subscription = manager.Subscribe(trackId, e =>
        {
            events.Enqueue(e);
            if (e.Type is JobEventType.Done or JobEventType.Error) done.Set();
        });
        manager.Start();
        manager.Resume(trackId);
        Assert.True(done.Wait(TimeSpan.FromSeconds(timeoutSeconds)), $"{trackId} was not finished within {timeoutSeconds}s");
        var error = events.FirstOrDefault(e => e.Type == JobEventType.Error);
        Assert.True(error is null, "separation failed: " + error?.Message);
        manager.Stop(TimeSpan.FromSeconds(30));
        return new SplitRun(library.Info(trackId), clock.Elapsed.TotalSeconds, clock.Elapsed.TotalSeconds, clock.Elapsed.TotalSeconds, events.ToArray());
    }
}
