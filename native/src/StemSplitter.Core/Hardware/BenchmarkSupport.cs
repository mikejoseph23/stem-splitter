using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Hardware;

/// <summary>
/// Decorates a model to time every window. Uses the injected clock so a test with a manual clock sees exactly the time
/// its fake model says it took.
/// </summary>
internal sealed class TimedWindowModel : IWindowModel
{
    private readonly IWindowModel _inner;
    private readonly IClock _clock;
    private readonly List<double> _timings = new();

    public TimedWindowModel(IWindowModel inner, IClock clock)
    {
        _inner = inner;
        _clock = clock;
    }

    public ModelDescriptor Descriptor => _inner.Descriptor;

    /// <summary>Seconds each window took, in order.</summary>
    public IReadOnlyList<double> Timings => _timings;

    public void ResetTimings() => _timings.Clear();

    public void Infer(ReadOnlySpan<float> mix, Span<float> stems)
    {
        var start = _clock.UtcNow;
        _inner.Infer(mix, stems);
        _timings.Add((_clock.UtcNow - start).TotalSeconds);
    }

    /// <summary>Does not dispose the wrapped model: the caller owns it.</summary>
    public void Dispose() { }
}

/// <summary>A prepared clip and its chunk plan, for timing whole chunks.</summary>
internal sealed record ChunkRun(PreparedTrack Track, ChunkPlan Plan, int Stems);

internal static class BenchmarkChunks
{
    /// <summary>Deterministic music-like noise: a few sines plus a seeded noise floor. Compute time does not depend on content.</summary>
    public static AudioBuffer SyntheticClip(double seconds, int sampleRate = 44100, int channels = 2, int seed = 1)
    {
        long n = (long)Math.Round(seconds * sampleRate);
        var clip = new AudioBuffer(channels, n);
        var rng = new Random(seed);
        for (int c = 0; c < channels; c++)
        {
            var ch = clip.Channel(c);
            double f1 = 110.0 * (c + 1), f2 = 880.0 + 7 * c;
            for (long i = 0; i < n; i++)
            {
                double t = i / (double)sampleRate;
                ch[(int)i] = (float)(0.25 * Math.Sin(2 * Math.PI * f1 * t) + 0.1 * Math.Sin(2 * Math.PI * f2 * t) + 0.05 * (rng.NextDouble() * 2 - 1));
            }
        }
        return clip;
    }

    /// <summary>A one-chunk clip of <paramref name="chunkSeconds"/>, normalized and ready.</summary>
    public static ChunkRun Prepare(ISeparator separator, ModelDescriptor d, double chunkSeconds)
    {
        var clip = SyntheticClip(chunkSeconds, d.SampleRate, d.Channels);
        return Prepare(separator, clip, (int)Math.Round(chunkSeconds * d.SampleRate));
    }

    public static ChunkRun Prepare(ISeparator separator, AudioBuffer clip, int chunkSamples) =>
        new(separator.Prepare(clip), new ChunkPlan(clip.Length, chunkSamples), separator.Sources.Count);

    /// <summary>Separates chunk <paramref name="index"/> and returns the seconds it took.</summary>
    public static double TimeChunk(IClock clock, ChunkRun run, ISeparator separator, int index = 0)
    {
        var (start, end) = run.Plan.Bounds(index);
        var dest = new float[run.Stems * 2 * checked((int)(end - start))];
        var t0 = clock.UtcNow;
        separator.SeparateChunk(run.Track, run.Plan, index, dest);
        return (clock.UtcNow - t0).TotalSeconds;
    }
}
