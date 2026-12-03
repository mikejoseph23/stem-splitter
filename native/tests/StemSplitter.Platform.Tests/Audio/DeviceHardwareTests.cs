using System.Diagnostics;
using System.Text.Json;
using StemSplitter.Core.Platform;
using StemSplitter.Platform.Audio;
using StemSplitter.Tests;

namespace StemSplitter.Platform.Tests.Audio;

/// <summary>One audio device at a time: every class that opens a device joins this collection.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AudioDeviceCollection
{
    public const string Name = "audio-device";
}

/// <summary>
/// The real default output device. Quiet on purpose: the owner may be nearby, so every tone is -30 dBFS or lower.
/// Output needs no permission; input and monitoring are exercised through the app bundle (M15, M18, M20), because the
/// microphone permission belongs to the bundle.
/// </summary>
[Hardware]
[Collection(AudioDeviceCollection.Name)]
public class DeviceHardwareTests
{
    private const int Rate = 44100;
    private const int Stems = 4;
    private const float StemAmplitude = 0.0079f;   // four of them sum to at most 0.0316, i.e. -30 dBFS

    private readonly ITestOutputHelper _out;

    /// <summary>
    /// No sound at all: the master gain stays at zero while the device clock, the callbacks and the underrun counting all
    /// run. Always on Windows and Linux (BEAST and its WSL are a server, nobody is asked to listen); on a Mac set
    /// <c>STEM_SILENT_AUDIO=1</c>.
    /// </summary>
    internal static bool Silent => OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("STEM_SILENT_AUDIO") == "1";

    public DeviceHardwareTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public async Task Enumerates_output_devices_with_stable_ids_and_one_default()
    {
        await using var e = new MiniAudioEngine();
        Assert.True(e.Output.Supported, e.Output.Reason);
        var outputs = e.Devices(DeviceKind.Output);
        var inputs = e.Devices(DeviceKind.Input);
        foreach (var d in outputs.Concat(inputs)) _out.WriteLine($"{d.Kind,-6} {(d.IsDefault ? "*" : " ")} {d.Name}  [{d.Id}]");
        _out.WriteLine($"backend: {e.BackendName}");

        Assert.NotEmpty(outputs);
        Assert.Single(outputs, d => d.IsDefault);
        Assert.All(outputs, d => { Assert.False(string.IsNullOrWhiteSpace(d.Id)); Assert.False(string.IsNullOrWhiteSpace(d.Name)); });
        Assert.Equal(outputs.Count, outputs.Select(d => d.Id).Distinct().Count());
        // Stable: a second listing gives the same ids.
        Assert.Equal(outputs.Select(d => d.Id), e.Devices(DeviceKind.Output).Select(d => d.Id));
    }

    [Fact]
    public async Task Opens_a_device_by_id_starts_and_stops()
    {
        await using var e = new MiniAudioEngine();
        var seen = new List<AudioEngineStatus>();
        e.StatusChanged += status => { lock (seen) seen.Add(status); };
        var device = e.Devices(DeviceKind.Output).Single(d => d.IsDefault);
        e.Open(new AudioEngineConfig(device.Id, null, Stems));
        Assert.Equal(AudioEngineStatus.Stopped, e.Status);
        e.SetMasterGain(0f);   // silent: this test is about the lifecycle
        var tone = Tone(Rate / 2, 0);
        Assert.Equal(Rate / 2, e.Write(tone, 0));
        e.Start();
        Assert.Equal(AudioEngineStatus.Running, e.Status);
        await Task.Delay(250, TestContext.Current.CancellationToken);
        e.Stop();
        Assert.Equal(AudioEngineStatus.Stopped, e.Status);
        long played = e.Clock.FramesPlayed;
        Assert.InRange(played, Rate / 10, Rate / 2);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(played, e.Clock.FramesPlayed);   // stopped means stopped
        e.Close();
        Assert.Equal(AudioEngineStatus.Closed, e.Status);
        lock (seen) Assert.Equal(new[] { AudioEngineStatus.Stopped, AudioEngineStatus.Running, AudioEngineStatus.Stopped, AudioEngineStatus.Closed }, seen);
        Assert.Throws<InvalidOperationException>(() => e.Open(new AudioEngineConfig("no-such-device", null, Stems)));
    }

    [Fact]
    public async Task Plays_sixty_seconds_of_four_stems_with_no_underrun_while_managed_code_allocates()
    {
        await using var e = new MiniAudioEngine();
        Assert.True(e.Output.Supported, e.Output.Reason);
        e.Open(new AudioEngineConfig(null, null, Stems));
        if (Silent) e.SetMasterGain(0f);
        const int seconds = 60;
        long target = (long)seconds * Rate;

        // Prime one second, then a feeder thread keeps about one second queued, as the player will.
        long written = 0;
        const int block = 1024;
        var buffer = new float[block * Stems * 2];
        void Fill(long upTo)
        {
            while (written < upTo)
            {
                Tone(buffer, block, written);
                int n = e.Write(buffer, 0);
                written += n;
                if (n < block) return;
            }
        }
        Fill(Rate);

        using var stop = new CancellationTokenSource();
        // Heavy but app-like: a churning live set of about 64 MB, constant allocation, and a blocking compacting gen-2
        // collection every 100,000 allocations. (A live set ten times larger made single pauses longer than the
        // feeder's one-second lead on a loaded machine; that starves the feeder, which is managed, not the callback.)
        long allocations = 0, collections = 0;
        double maxForcedPauseMs = 0;
        var allocator = new Thread(() =>
        {
            var rng = new Random(1);
            var keep = new List<byte[]>();
            var sw = new Stopwatch();
            while (!stop.IsCancellationRequested)
            {
                for (int i = 0; i < 2000; i++) keep.Add(new byte[rng.Next(16, 64 * 1024)]);
                allocations += 2000;
                if (keep.Count > 4000) keep.RemoveRange(0, 2000);
                if (allocations % 100_000 == 0)
                {
                    sw.Restart();
                    GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
                    maxForcedPauseMs = Math.Max(maxForcedPauseMs, sw.Elapsed.TotalMilliseconds);
                    collections++;
                }
            }
        }) { IsBackground = true, Name = "allocator" };

        var feeder = new Thread(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                if (e.QueuedFrames < Rate) Fill(Math.Min(written + Rate / 4, target + Rate));
                Thread.Sleep(10);
            }
        }) { IsBackground = true, Name = "feeder" };

        allocator.Start();
        feeder.Start();
        var wall = Stopwatch.StartNew();
        e.Start();
        while (e.Clock.FramesPlayed < target && wall.Elapsed < TimeSpan.FromSeconds(seconds + 15))
            await Task.Delay(200, TestContext.Current.CancellationToken);
        e.Stop();   // before the feeder stops, so the end of the test is not an underrun
        stop.Cancel();
        feeder.Join();
        allocator.Join();

        var clock = e.Clock;
        var stats = e.Stats;
        var report = new
        {
            measuredUtc = DateTimeOffset.UtcNow,
            backend = e.BackendName,
            device = e.Devices(DeviceKind.Output).FirstOrDefault(d => d.IsDefault)?.Name,
            wallSeconds = Math.Round(wall.Elapsed.TotalSeconds, 2),
            framesPlayed = clock.FramesPlayed,
            underruns = clock.Underruns,
            underrunFrames = stats.UnderrunFrames,
            outputLatencyMs = Math.Round(clock.OutputLatencySeconds * 1000, 2),
            deviceSampleRate = stats.DeviceSampleRate,
            devicePeriodFrames = stats.DevicePeriodFrames,
            devicePeriodMs = stats.DeviceSampleRate > 0 ? Math.Round(stats.DevicePeriodFrames / stats.DeviceSampleRate * 1000, 2) : 0,
            callbacks = stats.Callbacks,
            callbackFramesAt44k = new { min = stats.CallbackFramesMin, max = stats.CallbackFramesMax },
            managedAllocations = allocations,
            forcedGen2Collections = collections,
            longestForcedGen2Ms = Math.Round(maxForcedPauseMs, 1),
            gcPauseMs = Math.Round(GC.GetTotalPauseDuration().TotalMilliseconds, 1),
        };
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        _out.WriteLine(json);
        WriteReport(json);

        Assert.True(clock.FramesPlayed >= target, $"played {clock.FramesPlayed} of {target} frames");
        Assert.Equal(0, clock.Underruns);
        Assert.Equal(0, stats.UnderrunFrames);
        Assert.True(collections > 0, "the allocator never forced a collection");
        Assert.True(clock.OutputLatencySeconds > 0, "the device reported no output latency");
    }

    /// <summary>Four quiet sines, one per stem, so the stems are told apart by ear if anyone listens.</summary>
    private static float[] Tone(int frames, long start)
    {
        var f = new float[frames * Stems * 2];
        Tone(f, frames, start);
        return f;
    }

    private static void Tone(float[] dest, int frames, long start)
    {
        ReadOnlySpan<double> hz = stackalloc double[] { 110, 220, 330, 440 };
        for (int i = 0; i < frames; i++)
        {
            double t = (double)(start + i) / Rate;
            for (int s = 0; s < Stems; s++)
            {
                float v = StemAmplitude * (float)Math.Sin(2 * Math.PI * hz[s] * t);
                dest[(i * Stems + s) * 2] = v;
                dest[(i * Stems + s) * 2 + 1] = v;
            }
        }
    }

    /// <summary>Leaves the measurements in native/artifacts/gate/audio-hardware.json for the summary.</summary>
    private void WriteReport(string json)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && dir.Name != "artifacts") dir = dir.Parent;
        // Not under native/artifacts (a published test host on another machine): STEM_REPORT_DIR, else nowhere.
        string? root = dir?.FullName ?? Environment.GetEnvironmentVariable("STEM_REPORT_DIR");
        if (root is null) return;
        var gate = Directory.CreateDirectory(dir is not null ? Path.Combine(root, "gate") : root);
        var path = Path.Combine(gate.FullName, "audio-hardware.json");
        File.WriteAllText(path, json);
        _out.WriteLine($"written to {path}");
    }
}
