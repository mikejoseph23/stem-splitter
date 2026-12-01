#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Live;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Core.Settings;
using StemSplitter.Core.Tests.Models;

namespace StemSplitter.Core.Tests.Live;

/// <summary>The simulated capture device: pace, drift, jitter, the end of the audio, and the <c>--simulate</c> entry point.</summary>
public class SyntheticCaptureSourceTests
{
    private static float[] Ramp(int frames, int channels) =>
        Enumerable.Range(0, frames * channels).Select(i => (float)(i / channels) / frames).ToArray();

    private static long ReadAll(SyntheticCaptureSource source, List<float>? into = null)
    {
        var buffer = new float[4096];
        long frames = 0;
        int n;
        while ((n = source.Read(buffer)) > 0)
        {
            into?.AddRange(buffer.AsSpan(0, n).ToArray());
            frames += n / source.Format.Channels;
        }
        return frames;
    }

    [Fact]
    public void Delivers_whole_periods_at_the_device_rate_and_the_audio_in_order()
    {
        var clock = new ManualClock();
        var audio = Ramp(48000, 2);
        using var source = new SyntheticCaptureSource(audio, new AudioFormat(48000, 2), clock, new SyntheticCaptureOptions { PeriodFrames = 480 });
        Assert.Equal(0, source.Read(new float[64])); // not started
        source.Start();
        var got = new List<float>();
        Assert.Equal(0, ReadAll(source, got));
        clock.Advance(TimeSpan.FromMilliseconds(25)); // two whole periods (10 ms each) have arrived
        Assert.Equal(960, ReadAll(source, got));
        clock.Advance(TimeSpan.FromMilliseconds(975));
        Assert.Equal(48000 - 960, ReadAll(source, got));
        Assert.Equal(audio, got.ToArray());
    }

    [Fact]
    public void Drift_changes_the_pace_against_the_injected_clock()
    {
        var clock = new ManualClock();
        using var source = new SyntheticCaptureSource(new float[44100 * 200], new AudioFormat(44100, 1), clock,
            new SyntheticCaptureOptions { DriftPpm = 1000, PeriodFrames = 441, AtEnd = SyntheticEnd.Silence });
        source.Start();
        clock.Advance(TimeSpan.FromSeconds(100));
        long frames = ReadAll(source);
        Assert.InRange(frames, 4414410 - 441, 4414410); // 100 s at 44100 * 1.001
    }

    [Fact]
    public void Jitter_delays_arrivals_without_losing_or_reordering_audio()
    {
        var clock = new ManualClock();
        var audio = Ramp(44100, 2);
        using var source = new SyntheticCaptureSource(audio, new AudioFormat(44100, 2), clock,
            new SyntheticCaptureOptions { Jitter = TimeSpan.FromMilliseconds(20), PeriodFrames = 441, AtEnd = SyntheticEnd.Stop, Seed = 3 });
        source.Start();
        var got = new List<float>();
        long early = 0;
        for (int ms = 1; ms <= 1100; ms++)
        {
            clock.Advance(TimeSpan.FromMilliseconds(1));
            long n = ReadAll(source, got);
            if (ms <= 1000) early = Math.Max(early, ms * 44 - got.Count / 2); // how far behind real time it fell
        }
        Assert.Equal(audio, got.ToArray());
        Assert.InRange(early, 441, 441 + 20 * 44 + 44); // at most a period plus the jitter
    }

    [Fact]
    public void At_the_end_it_stops_loops_or_plays_silence()
    {
        var clock = new ManualClock();
        var audio = Ramp(1000, 1);
        var quits = 0;
        using var stop = new SyntheticCaptureSource(audio, new AudioFormat(44100, 1), clock, new SyntheticCaptureOptions { PeriodFrames = 100, AtEnd = SyntheticEnd.Stop });
        stop.Changed += e => { if (e.Kind == CaptureEventKind.SourceQuit) quits++; };
        using var loop = new SyntheticCaptureSource(audio, new AudioFormat(44100, 1), clock, new SyntheticCaptureOptions { PeriodFrames = 100, AtEnd = SyntheticEnd.Loop });
        using var silence = new SyntheticCaptureSource(audio, new AudioFormat(44100, 1), clock, new SyntheticCaptureOptions { PeriodFrames = 100 });
        stop.Start();
        loop.Start();
        silence.Start();
        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(1000, ReadAll(stop));
        Assert.True(stop.ReachedEnd);
        Assert.Equal(0, ReadAll(stop));
        Assert.Equal(1, quits);

        var looped = new List<float>();
        Assert.Equal(44100, ReadAll(loop, looped));
        Assert.Equal(audio, looped.Skip(1000).Take(1000).ToArray());
        Assert.False(loop.ReachedEnd);

        var quiet = new List<float>();
        Assert.Equal(44100, ReadAll(silence, quiet));
        Assert.All(quiet.Skip(1000), v => Assert.Equal(0f, v));
    }

    [Fact]
    public void Simulate_decodes_a_file_and_plays_it_into_a_session_named_after_it()
    {
        using var jobs = new JobRig();
        using var paths = new ModelTestPaths();
        using var settings = new SettingsStore(paths, new SettingsStoreOptions { FlushDelay = TimeSpan.Zero });
        var clock = new ManualClock();
        var model = new Engine.FakeWindowModel(segmentSamples: 4410);
        var factory = new LiveSessionFactory(() => model, new TierPolicyHolder(TierPolicyHolder.Gpu), null, jobs.Library, settings, jobs.Decoder, clock,
            new LiveSessionOptions { RunThreads = false });
        string file = jobs.Source(seed: 4, length: 30000);

        using var session = factory.StartSimulated(file, new SyntheticCaptureOptions { AtEnd = SyntheticEnd.Stop });
        Assert.Equal(Path.GetFileNameWithoutExtension(file), session.SourceName);
        clock.Advance(TimeSpan.FromSeconds(1));
        session.PumpCapture();
        session.RunWorker();
        Assert.Equal(30000, session.CapturedSamples);
        session.Stop();
        Assert.Equal(30000, session.FinalSamples);
    }
}
