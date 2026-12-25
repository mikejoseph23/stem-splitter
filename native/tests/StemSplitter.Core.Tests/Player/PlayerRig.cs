#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Core.Settings;
using StemSplitter.Core.Tests.Models;

namespace StemSplitter.Core.Tests;

/// <summary>
/// A real player over a real library and job manager (a fake decoder and a fake separator whose stems are a known
/// function of the audio), a <see cref="FakeAudioEngine"/> and a <see cref="ManualClock"/>. Nothing here depends on real
/// time: <see cref="Tick"/> moves the clock and runs one feeder step.
/// </summary>
internal sealed class PlayerRig : IDisposable
{
    public const int SampleRate = 44100;

    private readonly HeldChunk? _held;

    /// <summary>The test tracks are a few thousand samples, so the "close enough to the end to start over" window is a few samples, not the web's 50 ms.</summary>
    public const int RestartSamples = 20;

    public PlayerRig(
        int chunkSamples = 1000,
        TierPolicy? tier = null,
        string? settingsJson = null,
        bool runFeeder = false,
        bool startJobs = true,
        Action<FakeSeparator>? configure = null,
        HeldChunk? held = null,
        int loopFade = 0,
        double minLoopSeconds = 10.0 / SampleRate,
        Core.Tempo.ITempoDetector? tempo = null,
        string? otherSongs = null)
    {
        Jobs = new JobRig(chunkSamples, library: otherSongs is null ? null : new Core.Library.StemLibraryOptions { OtherSongs = otherSongs });
        configure?.Invoke(Jobs.Separator);
        _held = held;
        held?.Attach(Jobs.Separator);
        Paths = new ModelTestPaths();
        if (settingsJson is not null)
        {
            Directory.CreateDirectory(Paths.DataRoot);
            File.WriteAllText(Paths.SettingsFile, settingsJson);
        }
        Clock = new ManualClock();
        Audio = new FakeAudioEngine(Clock);
        Settings = new SettingsStore(Paths, new SettingsStoreOptions { FlushDelay = TimeSpan.Zero });
        Tier = new TierPolicyHolder(tier ?? TierPolicyHolder.Gpu);
        Player = new StemPlayer(Jobs.Library, Jobs.Manager, Audio, Settings, Tier, new PlayerOptions { RunFeeder = runFeeder, RestartThresholdSeconds = RestartSamples / (double)SampleRate, LoopFadeFrames = loopFade, MinLoopSeconds = minLoopSeconds }, tempo: tempo);
        if (startJobs) Jobs.Manager.Start();
        if (runFeeder) Player.Start();
        Player.Changed += s => { lock (Seen) Seen.Add(s); };
    }

    public JobRig Jobs { get; }
    public ModelTestPaths Paths { get; }
    public ManualClock Clock { get; }
    public FakeAudioEngine Audio { get; }
    public SettingsStore Settings { get; }
    public TierPolicyHolder Tier { get; }
    public StemPlayer Player { get; }

    /// <summary>Every snapshot the player announced, in order.</summary>
    public List<PlayerSnapshot> Seen { get; } = new();

    public PlayerSnapshot Now => Player.Current;

    /// <summary>Opens a track made from a seed and a length. The job worker starts on it if it is running.</summary>
    public async Task<(PlayerTrack Track, int Seed)> LoadAsync(int seed, long length)
    {
        var track = await Player.LoadFileAsync(Jobs.Source(seed, length));
        return (track!, seed);
    }

    /// <summary>Moves the audio clock forward by this many frames and runs one feeder step.</summary>
    public void Tick(long frames)
    {
        Clock.Advance(TimeSpan.FromTicks((long)Math.Round(frames * 10_000_000.0 / SampleRate)));
        Player.Pump();
    }

    /// <summary>Time passing with the engine stopped or nothing queued: the clock moves, the feeder steps, no frames are played.</summary>
    public void Idle(long frames) => Tick(frames);

    /// <summary>Reads everything the engine has played so far (post-master, interleaved L R).</summary>
    public float[] ReadTap()
    {
        var all = new List<float>();
        var buf = new float[4096];
        int n;
        while ((n = Audio.ReadRecordTap(buf)) > 0) all.AddRange(buf.Take(n * 2));
        return all.ToArray();
    }

    /// <summary>The mix the fake separator makes of <paramref name="count"/> samples from <paramref name="start"/>, as the engine renders it: stems summed in order after their gains, interleaved L R.</summary>
    public static float[] Expected(int seed, long start, int count, double[]? gains = null, double master = 1)
    {
        var mix = new float[count * 2];
        for (int i = 0; i < count; i++)
        {
            for (int c = 0; c < 2; c++)
            {
                float sum = 0;
                for (int s = 0; s < LibraryKit.Sources.Length; s++)
                {
                    float g = gains is null ? 1f : (float)gains[s];
                    sum += FakeSeparator.Expected(seed, s, c, start + i) * g;
                }
                mix[i * 2 + c] = sum * (float)master;
            }
        }
        return mix;
    }

    /// <summary>The library stores int16, so a stem is within half a step of the float the separator made.</summary>
    public const float Tolerance = 1.5e-4f;

    public static void AssertAudio(float[] expected, float[] actual, string what)
    {
        Assert.True(expected.Length == actual.Length, $"{what}: expected {expected.Length / 2} frames, got {actual.Length / 2}");
        for (int i = 0; i < expected.Length; i++)
            Assert.True(Math.Abs(expected[i] - actual[i]) <= Tolerance, $"{what}: frame {i / 2} channel {i % 2}: expected {expected[i]}, got {actual[i]}");
    }

    public void WaitUntil(Func<bool> condition, string what, int seconds = 20)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException($"timed out waiting for {what}");
            Thread.Sleep(5);
        }
    }

    public void WaitChunk(string trackId, int index) =>
        WaitUntil(() => Jobs.Library.Info(trackId).ChunksReady[index], $"chunk {index} of {trackId}");

    public void Dispose()
    {
        _held?.Dispose(); // lets a worker that is still held go, or disposing the job manager would wait for it
        Player.Dispose();
        Settings.Dispose();
        Jobs.Dispose();
        Paths.Dispose();
    }
}
