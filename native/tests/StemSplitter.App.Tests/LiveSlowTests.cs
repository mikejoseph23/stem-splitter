#pragma warning disable xUnit1051 // slow tests: a cancelled test run is handled by the timeouts below
using System.Diagnostics;
using StemSplitter.App.State;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Settings;
using StemSplitter.Hosting;
using StemSplitter.Tests;
using StemSplitter.ViewModels;
using StemSplitter.ViewModels.State;
using static StemSplitter.App.Tests.FilePlayerSlowTests;

namespace StemSplitter.App.Tests;

/// <summary>
/// A live session driven from the window's view model, end to end, the way the owner will drive it: a real host (the real
/// engine, real ffmpeg, a temp library), the head's feed and bus, a fake sound card that keeps real time, and a file
/// played in as if it were captured (<c>capture.start --simulate</c>, the same thing the test-only picker row starts).
/// Keep-stems is on: the session is rewound, replayed, followed to the edge again and stopped, and the drawer shows it and
/// plays it like any track. Nothing is captured and no permission is needed.
/// </summary>
[Slow]
[Collection("m14-native")]
public class LiveSlowTests
{
    private const double FixtureSeconds = 26;

    [Fact]
    public async Task A_simulated_session_starts_keeps_its_stems_rewinds_stops_and_replays_from_the_drawer()
    {
        var paths = Paths.Find();
        string fixture = await Fixture.EnsureAsync(paths, FixtureSeconds);
        string temp = Directory.CreateTempSubdirectory("stem-m21").FullName;
        try
        {
            var options = new HostOptions
            {
                LibraryRoot = Path.Combine(temp, "library"),
                DataRoot = paths.ModelDataRoot,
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
            var ui = new PumpedDispatcher();
            using var vm = new MainWindowViewModel(bus, feed, ui);
            await vm.InitializeAsync();
            await vm.Settings.Close();
            vm.Live.SimulateEnabled = true;

            // The data root is shared with the other slow tests and keeps the saved mixer between runs: start from a known mix.
            var commands = new StemSplitter.ViewModels.Commands.BusClient(bus);
            Assert.Null(await commands.RunAsync("mixer.reset"));

            // Settings: keep live stems. The sheet's switch saves through settings.set.
            await vm.Settings.Open();
            vm.Settings.KeepLiveStems = true;
            var settings = app.Host.Get<SettingsStore>();
            await WaitFor(vm, feed, ui, () => settings.KeepLiveStems, "the keep-stems setting", 10);
            await vm.Settings.Close();

            // Start the simulated session.
            var clock = Stopwatch.StartNew();
            await vm.Live.StartSimulated(fixture);
            ui.Pump();
            vm.OnFrame(0.016);
            Assert.True(vm.IsLiveView);
            Assert.Equal("fixture-26s", vm.Live.SourceName);
            Assert.True(vm.Live.KeepingStems);
            Assert.True(vm.Live.IsFilling);
            double delay = vm.Live.DelaySeconds;
            Assert.InRange(delay, 7.8, 12);
            Assert.Equal($"Stems play {delay:0.0} s after fixture-26s.", vm.Live.DelayText);

            // The delay fills, then the separated sound is on air.
            await WaitFor(vm, feed, ui, () => !vm.Live.IsFilling, "the delay to fill", delay + 20);
            Assert.Equal(StatusKind.Live, vm.Status.Kind);
            await WaitFor(vm, feed, ui, () => vm.Live.SecondsCaptured >= delay + 7, "seven seconds of separated audio", delay + 30);
            Assert.True(vm.Live.CanRewind);
            Assert.True(vm.CanPlay);
            Assert.InRange(vm.Duration, 5, vm.Live.SecondsCaptured - delay + 1); // the seekable part is what has come out

            // Drag the bar back to 2 s: it replays, still separated, the mixer still working.
            await vm.SeekTo(2);
            await WaitFor(vm, feed, ui, () => !vm.Live.AtLiveEdge, "the player to leave the live edge", 10);
            double at = vm.Position;
            Assert.InRange(at, 1.5, 4);
            Assert.Null(await commands.RunAsync("stem.mute", new { stem = "vocals", on = true })); // the karaoke case
            await WaitFor(vm, feed, ui, () => feed.Current.Stems[3].Mute, "the mute", 10);
            await WaitFor(vm, feed, ui, () => vm.Position > at + 1, "the replay to move on", 10);
            Assert.False(vm.Live.AtLiveEdge);
            Assert.Equal("Replaying fixture-26s", vm.Status.Text);

            // Back to the edge.
            await vm.Live.BackToLive();
            await WaitFor(vm, feed, ui, () => vm.Live.AtLiveEdge, "the live edge", 10);
            Assert.Equal("Live", vm.Live.BehindEdgeText);
            double capturedAtStop = vm.Live.SecondsCaptured;

            // Stop: the stems are finalized as a library track, and the drawer shows it.
            await vm.Live.Stop();
            ui.Pump();
            Assert.False(vm.IsLiveView);
            Assert.NotNull(vm.Live.KeptTitle);
            var item = Assert.Single(vm.Library.Items);
            Assert.True(item.IsCapture);
            Assert.True(item.IsComplete);
            Assert.InRange(item.Track.Duration, capturedAtStop - 1, capturedAtStop + 3);

            // It replays like any track: open it from the drawer, play, the stems are the model's.
            await item.LoadCommand.ExecuteAsync(null);
            ui.Pump();
            Assert.True(feed.Current.Track!.IsCapture);
            Assert.Equal(4, vm.Strips.Count);
            Assert.True(vm.Strips[3].IsMuted); // the live session's mixer carried over
            await vm.TogglePlay();
            await WaitFor(vm, feed, ui, () => feed.Current.Status == PlayerStatus.Playing && feed.Current.Position > 1, "the replay from the library", 30);
            Assert.Null(feed.Current.Error);

            // Leave the shared data root as it was found.
            Assert.Null(await commands.RunAsync("mixer.reset"));
            Assert.Null(await commands.RunAsync("settings.set", new { keepLiveStems = false }));
            Console.WriteLine($"M21 part A end to end: delay {delay:0.00} s, captured {capturedAtStop:0.0} s, kept {item.Track.Duration:0.0} s, total {clock.Elapsed.TotalSeconds:0.0} s");
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); }
            catch (IOException) { }
        }
    }

    private static async Task WaitFor(MainWindowViewModel vm, CorePlayerFeed feed, PumpedDispatcher ui, Func<bool> condition, string what, double seconds)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed.TotalSeconds > seconds)
                Assert.Fail($"timed out after {seconds:0} s waiting for {what}; the player is {feed.Current.Status} at {feed.Current.Position:0.00} s, error: {feed.Current.Error ?? "none"}");
            ui.Pump();
            vm.OnFrame(0.016);
            await Task.Delay(16);
        }
        ui.Pump();
        vm.OnFrame(0.016);
    }
}
