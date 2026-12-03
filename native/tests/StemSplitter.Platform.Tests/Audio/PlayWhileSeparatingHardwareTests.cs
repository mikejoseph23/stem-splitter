#pragma warning disable xUnit1051 // hardware lane: a cancelled test run is handled by the timeouts below
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Jobs;
using StemSplitter.Core.Library;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Core.Settings;
using StemSplitter.Platform.Audio;
using StemSplitter.Platform.Mac;
using StemSplitter.Platform.Windows;
using StemSplitter.Tests;

namespace StemSplitter.Platform.Tests.Audio;

/// <summary>
/// The player the way the app runs it: a real <see cref="StemPlayer"/> over a real library and job manager, on this OS's real
/// audio device (<see cref="WindowsAudioEngine"/> on Windows, <see cref="MacAudioEngine"/> on a Mac), playing a whole
/// song from its first chunk while the job manager is still separating the rest. Only the model is a stand in: a
/// <see cref="FakeWindowModel"/> that burns a core for a fixed share of each window's length, as real inference does, so the
/// audio callback competes with a CPU bound worker. The decoder is a synthetic song generated in memory (no ffmpeg, no files
/// from <c>test-tracks/</c>).
///
/// Silent: the player's master fader is at its bottom stop, the engine's master meter must read 0 all the way through, and
/// nobody is asked to listen, so this runs on a machine nobody sits at. The device clock, the callback and the underrun
/// count all keep running. <c>STEM_SONG_SECONDS</c> sets the song length (default 60 s; the Windows done-when ran 210 s and
/// longer), <c>STEM_SONG_LEVEL</c> scales the song (default 1; use 0.01 the first time on a new machine, so that a wrong gain
/// is a whisper), <c>STEM_REPORT_DIR</c> keeps the numbers as <c>audio-play-while-separating.json</c>.
/// </summary>
[Hardware]
[Collection(AudioDeviceCollection.Name)]
public class PlayWhileSeparatingHardwareTests
{
    private const int Rate = 44100;

    /// <summary>Share of a window's length the stand in model spends computing: 0.25 is four times realtime, like a GPU tier machine.</summary>
    private const double ModelShare = 0.25;

    private readonly ITestOutputHelper _out;

    public PlayWhileSeparatingHardwareTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public async Task A_full_song_plays_from_its_first_chunk_while_it_separates_with_no_dropout()
    {
        double seconds = double.Parse(Environment.GetEnvironmentVariable("STEM_SONG_SECONDS") ?? "60", CultureInfo.InvariantCulture);
        float level = float.Parse(Environment.GetEnvironmentVariable("STEM_SONG_LEVEL") ?? "1", CultureInfo.InvariantCulture);
        long samples = (long)(seconds * Rate);
        string temp = Directory.CreateTempSubdirectory("stem-play-sep").FullName;
        try
        {
            MiniAudioEngine engine = OperatingSystem.IsWindows() ? new WindowsAudioEngine()
                : OperatingSystem.IsLinux() ? new StemSplitter.Platform.Linux.LinuxAudioEngine()
                : new MacAudioEngine();
            await using var engineScope = engine;
            Assert.True(engine.Output.Supported, engine.Output.Reason);

            var paths = new TempPaths(temp);
            using var library = new StemLibrary(paths.LibraryRoot);
            using var model = new BusyWindowModel(ModelShare);
            using var jobs = new JobManager(library, new GridSeparator(model), new SongDecoder(samples, level), new JobManagerOptions());
            using var settings = new SettingsStore(paths, new SettingsStoreOptions { FlushDelay = TimeSpan.Zero });
            using var player = new StemPlayer(library, jobs, engine, settings, new TierPolicyHolder(TierPolicyHolder.Gpu), new PlayerOptions());

            string source = Path.Combine(temp, "song.bin");
            File.WriteAllText(source, "synthetic");
            jobs.Start();
            player.Start();

            var track = await player.LoadFileAsync(source);
            Assert.NotNull(track);
            Assert.Equal(4, track.Sources.Count);
            player.SetMasterGain(-60);   // true silence (MixerLogic.DbToGain): the engine's master gain is 0 from the first frame
            var started = Stopwatch.StartNew();
            player.Play();

            // Poll the way a UI would, ten times a second, and keep what the numbers say.
            var times = new List<double>();
            var frames = new List<double>();
            long minQueued = long.MaxValue;
            float masterPeak = 0;
            double playStart = double.NaN, allSeparatedAt = double.NaN;
            // The device keeps asking for audio after the last sample of the track, so the engine counts one underrun at the very
            // end; the player does not call that a dropout. What matters is what happened before it.
            long underrunsBeforeEnd = 0, underrunFramesBeforeEnd = 0;
            double firstUnderrunAt = double.NaN;
            int readyAtStart = -1;
            var stemPeaks = new float[4];
            var deadline = TimeSpan.FromSeconds(seconds + 90);
            while (player.Current.Status != PlayerStatus.Ended)
            {
                if (started.Elapsed > deadline) Assert.Fail($"timed out; the player is {player.Current.Status} at {player.Current.Position:0.0} s, error: {player.Current.Error ?? "none"}");
                var snap = player.Current;
                Assert.NotEqual(PlayerStatus.Error, snap.Status);
                var clock = engine.Clock;
                if (clock.FramesPlayed > 0)
                {
                    if (double.IsNaN(playStart)) { playStart = started.Elapsed.TotalSeconds; readyAtStart = snap.ChunksReady.Count(r => r); }
                    if (snap.Position < seconds - 1.5)
                    {
                        underrunsBeforeEnd = Math.Max(underrunsBeforeEnd, clock.Underruns);
                        underrunFramesBeforeEnd = Math.Max(underrunFramesBeforeEnd, engine.Stats.UnderrunFrames);
                    }
                    if (clock.Underruns > 0 && double.IsNaN(firstUnderrunAt)) firstUnderrunAt = snap.Position;
                    times.Add(started.Elapsed.TotalSeconds);
                    frames.Add(clock.FramesPlayed);
                    if (started.Elapsed.TotalSeconds - playStart > 3 && snap.Position < seconds - 1.5) minQueued = Math.Min(minQueued, engine.QueuedFrames);
                }
                if (double.IsNaN(allSeparatedAt) && snap.ChunksReady.Count > 0 && snap.ChunksReady.All(r => r)) allSeparatedAt = started.Elapsed.TotalSeconds;
                engine.ReadLevels(stemPeaks, out _, out float master);
                masterPeak = Math.Max(masterPeak, master);
                await Task.Delay(100);
            }
            double wall = started.Elapsed.TotalSeconds;

            var final = player.Current;
            var stats = engine.Stats;
            double driftPpm = DriftPpm(times, frames);
            int chunks = final.ChunksReady.Count;
            var report = new
            {
                measuredUtc = DateTimeOffset.UtcNow,
                os = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                backend = engine.BackendName,
                device = engine.Devices(DeviceKind.Output).FirstOrDefault(d => d.IsDefault)?.Name,
                songSeconds = seconds,
                wallSeconds = Math.Round(wall, 2),
                model = new { realtimeFactor = 1 / ModelShare, note = "FakeWindowModel plus a CPU bound spin of 25% of each window's length; no real model was used" },
                firstAudioAfterPlaySeconds = Math.Round(playStart, 2),
                chunks,
                chunksReadyWhenAudioStarted = readyAtStart,
                allChunksSeparatedAtSeconds = Math.Round(allSeparatedAt, 2),
                underrunsBeforeTheLastSecond = underrunsBeforeEnd,
                underrunFramesBeforeTheLastSecond = underrunFramesBeforeEnd,
                underrunsAtTheEnd = engine.Clock.Underruns - underrunsBeforeEnd,
                firstUnderrunAtSongSecond = double.IsNaN(firstUnderrunAt) ? (double?)null : Math.Round(firstUnderrunAt, 2),
                playerUnderruns = final.Underruns,
                underrunFrames = stats.UnderrunFrames,
                masterPeak,
                deviceClockDriftPpm = Math.Round(driftPpm, 1),
                minQueuedFramesAfterStartup = minQueued == long.MaxValue ? 0 : minQueued,
                outputLatencyMs = Math.Round(engine.Clock.OutputLatencySeconds * 1000, 2),
                deviceSampleRate = stats.DeviceSampleRate,
                devicePeriodFrames = stats.DevicePeriodFrames,
                devicePeriodMs = stats.DeviceSampleRate > 0 ? Math.Round(stats.DevicePeriodFrames / stats.DeviceSampleRate * 1000, 2) : 0,
                callbacks = stats.Callbacks,
                callbackFramesAt44k = new { min = stats.CallbackFramesMin, max = stats.CallbackFramesMax },
                reroutes = stats.Reroutes,
                gcPauseMs = Math.Round(GC.GetTotalPauseDuration().TotalMilliseconds, 1),
            };
            string json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
            _out.WriteLine(json);
            WriteReport(json);

            Assert.Equal(PlayerStatus.Ended, final.Status);
            Assert.InRange(final.Position, seconds - 0.5, seconds + 0.1);
            Assert.Null(final.Error);
            Assert.Equal(0, underrunsBeforeEnd);               // no dropout on the way: the device never ran dry mid song
            Assert.Equal(0, underrunFramesBeforeEnd);
            Assert.Equal(0, final.Underruns);                  // the player's own count, which leaves the end of the track out
            Assert.InRange(engine.Clock.Underruns, 0, 1);      // at most the one at the end
            Assert.True(readyAtStart < chunks, "the whole track was separated before the first sound: nothing played while it separated");
            Assert.True(allSeparatedAt > playStart, "separation finished before playback began");
            Assert.Equal(0f, masterPeak);                      // silent, as promised
            Assert.InRange(driftPpm, -2000, 2000);             // a wrong device rate would be tens of thousands
            Assert.True(engine.Clock.OutputLatencySeconds > 0, "the device reported no output latency");
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); }
            catch (IOException) { }
        }
    }

    /// <summary>Slope of frames played against wall time, as parts per million away from 44.1 kHz; the first seconds (device start) are left out.</summary>
    private static double DriftPpm(List<double> t, List<double> f)
    {
        int skip = t.FindIndex(x => x - t[0] > 3);
        if (skip < 0 || t.Count - skip < 20) return 0;
        double n = t.Count - skip, st = 0, sf = 0, stt = 0, stf = 0;
        for (int i = skip; i < t.Count; i++) { st += t[i]; sf += f[i]; stt += t[i] * t[i]; stf += t[i] * f[i]; }
        double slope = (n * stf - st * sf) / (n * stt - st * st);
        return (slope / Rate - 1) * 1e6;
    }

    /// <summary>Leaves the numbers in <c>STEM_REPORT_DIR</c> (or native/artifacts/gate when run from the repo) for the summary.</summary>
    private void WriteReport(string json)
    {
        string? dir = Environment.GetEnvironmentVariable("STEM_REPORT_DIR");
        if (dir is null)
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d is not null && d.Name != "artifacts") d = d.Parent;
            if (d is not null) dir = Path.Combine(d.FullName, "gate");
        }
        if (dir is null) return;
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "audio-play-while-separating.json");
        File.WriteAllText(path, json);
        _out.WriteLine($"written to {path}");
    }

    /// <summary>A song nobody owns: four slow chords with a beat and a little noise, stereo, deterministic.</summary>
    private sealed class SongDecoder : IAudioDecoder
    {
        private readonly long _samples;
        private readonly float _level;

        public SongDecoder(long samples, float level) { _samples = samples; _level = level; }

        public AudioBuffer Decode(string path, CancellationToken ct = default)
        {
            var wav = new AudioBuffer(2, _samples);
            var left = wav.Channel(0);
            var right = wav.Channel(1);
            double[][] chords = [[220, 277.18, 329.63], [174.61, 220, 261.63], [196, 246.94, 293.66], [164.81, 207.65, 246.94]];
            var rng = new Random(11);
            for (long i = 0; i < _samples; i++)
            {
                double t = (double)i / Rate;
                var chord = chords[(int)(t / 2.5) % chords.Length];
                double beat = Math.Exp(-8 * (t % 0.5));
                double v = 0;
                for (int k = 0; k < chord.Length; k++) v += 0.12 * Math.Sin(2 * Math.PI * chord[k] * t + k);
                v += 0.25 * beat * Math.Sin(2 * Math.PI * 55 * t);
                float n = (float)((rng.NextDouble() - 0.5) * 0.02);
                left[(int)i] = ((float)v + n) * _level;
                right[(int)i] = ((float)(v * 0.9) - n) * _level;
            }
            return wav;
        }
    }

    /// <summary>The fake model with the cost of a real one: each window holds one core busy for a share of the window's own length.</summary>
    private sealed class BusyWindowModel : IWindowModel
    {
        private readonly FakeWindowModel _inner = new();
        private readonly double _perWindowSeconds;

        public BusyWindowModel(double share) => _perWindowSeconds = share * _inner.Descriptor.SegmentSamples / Rate;

        public ModelDescriptor Descriptor => _inner.Descriptor;

        public void Infer(ReadOnlySpan<float> mix, Span<float> stems)
        {
            var watch = Stopwatch.StartNew();
            _inner.Infer(mix, stems);
            while (watch.Elapsed.TotalSeconds < _perWindowSeconds) Thread.SpinWait(200);
        }

        public void Dispose() => _inner.Dispose();
    }

    private sealed class TempPaths : IAppPaths
    {
        private readonly string _root;

        public TempPaths(string root) => _root = root;

        public string LibraryRoot => Path.Combine(_root, "library");
        public string DataRoot => Path.Combine(_root, "data");
        public string ModelsRoot => Path.Combine(DataRoot, "models");
        public string LogsRoot => Path.Combine(DataRoot, "logs");
        public string SettingsFile => Path.Combine(DataRoot, "settings.json");
        public string ControlEndpoint => Path.Combine(DataRoot, "ctl.sock");
        public string RecordingsRoot => Path.Combine(_root, "recordings");
    }
}
