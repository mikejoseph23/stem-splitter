#pragma warning disable xUnit1051 // slow tests: a cancelled test run is handled by the timeouts below
using System.Diagnostics;
using StemSplitter.App.State;
using StemSplitter.Core.Platform;
using StemSplitter.Hosting;
using StemSplitter.Tests;
using StemSplitter.ViewModels;
using StemSplitter.ViewModels.State;

namespace StemSplitter.App.Tests;

/// <summary>
/// The file player end to end, through the same wiring the window uses: a real <see cref="AppHost"/> (the real engine,
/// real ffmpeg, a temp library), the head's <see cref="CorePlayerFeed"/> and the real command bus under the window's
/// view model. A file is dropped, played from the start to the end, and the library lists it. The sound card is a fake
/// that keeps real time, so there is no sound and the dropouts can be counted.
/// </summary>
[Slow]
[Collection("m14-native")]
public class FilePlayerSlowTests
{
    private const double FixtureSeconds = 14;

    [Fact]
    public async Task A_dropped_file_plays_from_the_drop_to_the_end_and_is_in_the_library()
    {
        var paths = Paths.Find();
        string fixture = await Fixture.EnsureAsync(paths, FixtureSeconds);
        string temp = Directory.CreateTempSubdirectory("stem-m14").FullName;
        try
        {
            var options = new HostOptions
            {
                LibraryRoot = Path.Combine(temp, "library"),
                DataRoot = paths.ModelDataRoot, // the exported native model, compiled once for every slow test
                RecordingsRoot = Path.Combine(temp, "recordings"),
                FakeAudioDevice = true,
            };
            await using var app = AppHost.Create(options, new AppHostOptions { ShutdownTimeout = TimeSpan.FromSeconds(60) });
            await app.StartAsync();
            Assert.Null(app.ModelProblem);

            using var device = new RealTimeDevice(app.Host.Get<ManualClock>());
            var feed = new CorePlayerFeed();
            feed.Attach(app.Player);
            var bus = new GatedCommandBus(() => app.Commands, Task.CompletedTask, () => null);
            using var vm = new MainWindowViewModel(bus, feed, new ImmediateDispatcher());
            await vm.InitializeAsync();
            Assert.True(vm.IsEmptyView);
            Assert.True(vm.Library.IsEmpty);

            // Drop the file.
            var clock = Stopwatch.StartNew();
            await vm.OpenPaths([fixture]);
            Assert.False(vm.IsEmptyView);
            Assert.Equal("Fixture Artist - Fixture Song", vm.Title); // from the file's tags
            Assert.Equal(4, vm.Strips.Count);
            Assert.InRange(vm.Duration, FixtureSeconds - 0.2, FixtureSeconds + 0.2);

            // Space.
            await vm.TogglePlay();
            await WaitFor(vm, feed, () => feed.Current.Status == PlayerStatus.Playing && feed.Current.Position > 0, "the first audio", 60);
            double firstAudio = clock.Elapsed.TotalSeconds;
            Assert.True(vm.IsRolling);

            // Play on to the end, one frame at a time, as the window does. No dropout on the way (the fake card counts the
            // few frames it asks for in the instant between the last queued sample and the player noticing the end).
            await WaitFor(vm, feed, () => feed.Current.Position >= FixtureSeconds - 2, "the last seconds", FixtureSeconds + 30);
            Assert.Equal(0, app.Player.Current.Underruns);
            await WaitFor(vm, feed, () => feed.Current.Status == PlayerStatus.Ended, "the end of the track", FixtureSeconds + 30);
            Assert.Equal("Played to the end", vm.Status.Text);
            Assert.InRange(feed.Current.Position, FixtureSeconds - 0.2, FixtureSeconds + 0.1);
            Assert.False(vm.IsRolling);
            Assert.Equal(0, app.Player.Current.Underruns); // the end of the track is not a dropout
            Assert.True(feed.Current.ChunksReady.All(r => r));
            Assert.Null(feed.Current.Error);

            // Dropped files are in the library for the other version to find.
            await vm.Library.Refresh();
            var item = Assert.Single(vm.Library.Items);
            Assert.True(item.IsComplete);
            Assert.Equal("Fixture Artist - Fixture Song", item.Title);
            Console.WriteLine($"M14 end to end: first audio {firstAudio:0.00} s after the drop; played {feed.Current.Duration:0.0} s to the end in {clock.Elapsed.TotalSeconds:0.0} s");
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); }
            catch (IOException) { }
        }
    }

    private static async Task WaitFor(MainWindowViewModel vm, CorePlayerFeed feed, Func<bool> condition, string what, double seconds)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed.TotalSeconds > seconds)
                Assert.Fail($"timed out after {seconds:0} s waiting for {what}; the player is {feed.Current.Status} at {feed.Current.Position:0.00} s, error: {feed.Current.Error ?? "none"}");
            vm.OnFrame(0.016);
            await Task.Delay(16);
        }
        vm.OnFrame(0.016);
    }

    /// <summary>Plays the part of a sound card: moves the fake engine's clock at the pace of a real one.</summary>
    internal sealed class RealTimeDevice : IDisposable
    {
        private readonly ManualClock _clock;
        private readonly Thread _thread;
        private volatile bool _stop;

        public RealTimeDevice(ManualClock clock)
        {
            _clock = clock;
            _thread = new Thread(Run) { Name = "fake-sound-card", IsBackground = true, Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }

        private void Run()
        {
            var watch = Stopwatch.StartNew();
            var last = TimeSpan.Zero;
            while (!_stop)
            {
                Thread.Sleep(1);
                var now = watch.Elapsed;
                _clock.Advance(now - last);
                last = now;
            }
        }

        public void Dispose()
        {
            _stop = true;
            _thread.Join();
        }
    }

    internal sealed record Paths(string Native, string ModelDataRoot)
    {
        public static Paths Find()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            {
                if (!File.Exists(Path.Combine(dir.FullName, "StemSplitter.slnx"))) continue;
                string data = Path.Combine(dir.FullName, "artifacts", "test-data");
                Assert.True(Directory.Exists(Path.Combine(data, "models", "htdemucs", "htdemucs.net.mlpackage")),
                    "The native model is not exported for the slow lane. Run: native/spikes/engine/.venv-export/bin/python scripts/export_native_model.py --data-dir native/artifacts/test-data");
                return new Paths(dir.FullName, data);
            }
            throw new DirectoryNotFoundException("native/StemSplitter.slnx was not found above " + AppContext.BaseDirectory);
        }
    }

    /// <summary>A few seconds of tagged, music-like audio made once with ffmpeg and kept under <c>native/artifacts/test-fixtures/m14</c>.</summary>
    internal static class Fixture
    {
        public static async Task<string> EnsureAsync(Paths paths, double seconds)
        {
            string dir = Path.Combine(paths.Native, "artifacts", "test-fixtures", "m14");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, $"fixture-{seconds:0}s.flac");
            if (File.Exists(file)) return file;

            string? ffmpeg = new[] { "/opt/homebrew/bin/ffmpeg", "/usr/local/bin/ffmpeg", "/usr/bin/ffmpeg" }.FirstOrDefault(File.Exists);
            Assert.True(ffmpeg is not null, "ffmpeg is needed to make the slow-lane fixture");
            string temp = file + ".tmp.flac";
            var psi = new ProcessStartInfo(ffmpeg) { RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (string arg in new[]
            {
                "-y", "-loglevel", "error",
                "-f", "lavfi", "-i", $"sine=frequency=110:duration={seconds}",
                "-f", "lavfi", "-i", $"sine=frequency=440:duration={seconds}",
                "-f", "lavfi", "-i", $"anoisesrc=color=pink:amplitude=0.05:duration={seconds}",
                "-filter_complex", "amix=inputs=3:normalize=0,aformat=channel_layouts=stereo,volume=0.5",
                "-ar", "44100", "-metadata", "artist=Fixture Artist", "-metadata", "title=Fixture Song", temp,
            }) psi.ArgumentList.Add(arg);
            using var process = Process.Start(psi)!;
            string error = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.True(process.ExitCode == 0, $"ffmpeg could not make the fixture: {error}");
            File.Move(temp, file, overwrite: true);
            return file;
        }
    }
}

/// <summary>Every slow class that loads the native model shares one collection, so one runs at a time.</summary>
[CollectionDefinition("m14-native", DisableParallelization = true)]
public sealed class FilePlayerCollection;
