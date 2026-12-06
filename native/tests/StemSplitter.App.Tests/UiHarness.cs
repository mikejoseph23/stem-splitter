using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StemSplitter.App.Controls;
using StemSplitter.Core.Platform;
using StemSplitter.ViewModels;
using StemSplitter.ViewModels.Mock;

namespace StemSplitter.App.Tests;

/// <summary>A main window over a <see cref="MockSession"/>, shown on the headless platform, with helpers to move time.</summary>
internal sealed class UiHarness
{
    public static readonly DateTimeOffset Now = new(2026, 12, 1, 17, 0, 0, TimeSpan.Zero);

    public UiHarness(double width = 1440, double height = 900, MockScenario? scenario = null, IUpdateService? updates = null, WindowServices? services = null)
    {
        Mock = new MockSession(scenario, () => Now);
        Vm = new MainWindowViewModel(Mock, Mock, new AvaloniaUiDispatcher(), Mock.Scenario, () => Now, gainInterval: TimeSpan.Zero, updates: updates, services: services);
        Window = new MainWindow { DataContext = Vm, Width = width, Height = height };
        Window.Show();
        Pump();
    }

    public MockSession Mock { get; }
    public MainWindowViewModel Vm { get; }
    public MainWindow Window { get; }

    /// <summary>Runs queued UI work and a layout pass.</summary>
    public void Pump()
    {
        Dispatcher.UIThread.RunJobs();
        Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Moves the mock forward and lets the window catch up, as a frame would.</summary>
    public void Advance(double seconds, double step = 0.25)
    {
        for (var t = 0.0; t < seconds; t += step) Mock.Advance(Math.Min(step, seconds - t));
        Vm.OnFrame(0.016);
        Pump();
    }

    /// <summary>Hands the latest levels to every meter's render-thread visual.</summary>
    public void PushMeters()
    {
        Vm.OnFrame(0.016);
        foreach (var meter in Window.GetVisualDescendants().OfType<MeterControl>()) meter.Push();
        Pump();
    }

    public T Find<T>(string name) where T : class =>
        Window.GetVisualDescendants().OfType<Avalonia.StyledElement>().FirstOrDefault(e => e.Name == name) as T
        ?? throw new InvalidOperationException($"No element named {name}.");

    /// <summary>The center of a control in window coordinates.</summary>
    public Point CenterOf(Visual v) => v.TranslatePoint(new Point(v.Bounds.Width / 2, v.Bounds.Height / 2), Window) ?? default;

    /// <summary>
    /// Lets transitions and animations run for a little real time (drawers sliding, the scrim fading): the headless
    /// render timer only ticks when told to, and the animation clock follows real time.
    /// </summary>
    public void Settle(double seconds = 0.45)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(15);
        }
        Pump();
    }

    /// <summary>Renders the window and saves it as a PNG.</summary>
    public void Save(string path)
    {
        Settle();
        using var frame = Window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Nothing was rendered.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        frame.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }
}
