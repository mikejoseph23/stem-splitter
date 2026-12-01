using Avalonia.Headless.XUnit;
using StemSplitter.ViewModels;

namespace StemSplitter.App.Tests;

/// <summary>
/// Renders the three review images from real states reached through the mock: nothing is staged by hand. They go to
/// <c>.orchestrator/stem-splitter-native-plan/screenshots/</c> when that folder's parent exists (the owner's checkout),
/// or to <c>STEM_SCREENSHOT_DIR</c> when set; otherwise they are rendered and checked but not kept.
/// </summary>
public class ScreenshotTests
{
    private static string? OutputDir()
    {
        if (Environment.GetEnvironmentVariable("STEM_SCREENSHOT_DIR") is { Length: > 0 } dir) return dir;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            var plan = Path.Combine(d.FullName, ".orchestrator", "stem-splitter-native-plan");
            if (Directory.Exists(plan)) return Path.Combine(plan, "screenshots");
        }
        return null;
    }

    private static void Keep(UiHarness ui, string file)
    {
        var dir = OutputDir() ?? Path.Combine(Path.GetTempPath(), "stem-screenshots");
        var path = Path.Combine(dir, file);
        ui.Save(path);
        Assert.True(new FileInfo(path).Length > 10_000, $"{path} looks empty");
    }

    [AvaloniaFact]
    public async Task Player_playing()
    {
        // Separation a little faster than realtime, so the separated region visibly runs ahead of the playhead.
        var ui = new UiHarness(1440, 900, new StemSplitter.ViewModels.Mock.MockScenario { SeparationSpeed = 2.2 });
        await ui.Vm.InitializeAsync();
        await ui.Vm.OpenPath("/Users/me/Music/Tower of Power - What Is Hip.m4a");
        ui.Advance(4);
        await ui.Vm.TogglePlay();
        ui.Advance(41.6, 0.1);
        ui.Vm.HandleShortcut(Shortcut.Mute, 2);   // the bass player's case
        ui.Vm.Strips[3].GainDb = -4.5;
        ui.Vm.Strips[0].GainDb = 1.5;
        ui.Advance(0.3, 0.1);
        ui.PushMeters();
        Assert.Equal(StemSplitter.ViewModels.State.PlayerStatus.Playing, ui.Mock.Current.Status);
        Keep(ui, "player-playing.png");
    }

    [AvaloniaFact]
    public async Task Player_live()
    {
        var ui = new UiHarness(1440, 900);
        await ui.Vm.InitializeAsync();
        await ui.Vm.Live.OpenPicker();
        await ui.Vm.Live.Apps.First(a => a.Name == "Safari").StartCommand.ExecuteAsync(null);
        ui.Advance(9.5, 0.1);
        ui.Vm.HandleShortcut(Shortcut.Mute, 4);   // karaoke: vocals out
        await ui.Vm.Input.ToggleMonitor();
        await ui.Vm.Recorder.Toggle();
        ui.Advance(12.3, 0.1);
        ui.PushMeters();
        Assert.True(ui.Vm.IsLiveView);
        Keep(ui, "player-live.png");
    }

    [AvaloniaFact]
    public async Task Library_open()
    {
        var ui = new UiHarness(1440, 900);
        await ui.Vm.InitializeAsync();
        await ui.Vm.OpenPath("/Users/me/Music/Bootsy Collins - Hollywood Squares.mp3");
        ui.Advance(3);
        await ui.Vm.Library.Open();
        ui.Vm.Library.Items[3].AskDeleteCommand.Execute(null);
        ui.Advance(0.6, 0.1);   // let the drawer slide in
        Assert.True(ui.Vm.Library.IsOpen);
        Keep(ui, "library-open.png");
    }
}
