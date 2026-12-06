using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StemSplitter.App.Views;
using StemSplitter.ViewModels;

namespace StemSplitter.App.Tests;

/// <summary>
/// Help > Run Benchmark (M23): the menu item opens the window, which goes from Start to the result over the mock. The
/// two states are saved as images when <c>STEM_GALLERY_DIR</c> is set.
/// </summary>
public class BenchmarkWindowTests
{
    private static void Pump(Window w)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        w.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static T Find<T>(Window w, string name) where T : Control =>
        w.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name) ?? throw new InvalidOperationException($"No element named {name}.");

    private static void Shot(Window w, string name)
    {
        if (Environment.GetEnvironmentVariable("STEM_GALLERY_DIR") is not { Length: > 0 } dir) return;
        using var frame = w.CaptureRenderedFrame() ?? throw new InvalidOperationException("Nothing was rendered.");
        Directory.CreateDirectory(dir);
        frame.Save(Path.Combine(dir, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    [AvaloniaFact]
    public async Task The_help_menu_opens_the_window_which_runs_and_offers_Email_and_Copy()
    {
        var ui = new UiHarness();
        var menus = NativeMenu.GetMenu(ui.Window)!.Items.OfType<NativeMenuItem>().ToList();
        Assert.Equal(["File", "Practice", "Help"], menus.Select(m => m.Header));
        var help = menus[2].Menu!.Items.OfType<NativeMenuItem>().Where(i => i is not NativeMenuItemSeparator).Select(i => i.Header).ToList();
        Assert.Equal(["Keyboard Shortcuts", "Stem Splitter Guide", "Run Benchmark…"], help);

        ui.Window.ShowBenchmark();
        ui.Pump();
        var window = Assert.Single(ui.Window.OwnedWindows.OfType<BenchmarkWindow>());
        await ui.Vm.Benchmark.OpenAsync();
        Pump(window);
        Assert.True(Find<Button>(window, "BenchStart").IsVisible);
        Assert.False(Find<Button>(window, "BenchEmail").IsVisible);
        Shot(window, "benchmark-ready");

        await ui.Vm.Benchmark.StartCommand.ExecuteAsync(null);
        Pump(window);
        Assert.True(Find<Button>(window, "BenchEmail").IsVisible);
        Assert.True(Find<Button>(window, "BenchCopy").IsVisible);
        Assert.Contains("times faster", Find<SelectableTextBlock>(window, "BenchResult").Text);
        Shot(window, "benchmark-done");

        ui.Window.ShowBenchmark(); // a second press brings the same window forward
        Assert.Single(ui.Window.OwnedWindows.OfType<BenchmarkWindow>());
        window.Close();
    }
}
