using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using StemSplitter.ViewModels;

namespace StemSplitter.App;

/// <summary>
/// The main window. Views only: it maps keys, drops and the file picker onto the view model, drives the per-frame
/// refresh (position, meters), and scales sizes with the window. Every decision is in the view model or the core.
/// </summary>
public sealed partial class MainWindow : Window
{
    private TimeSpan? _lastFrame;
    private bool _frameLoop;
    private bool _initialized;

    public MainWindow()
    {
        InitializeComponent();
        _initialized = true;
        ApplySizeClass(ClientSize);

        // Tunnel: the window sees keys before any focused control, so Space never presses a focused button.
        AddHandler(KeyDownEvent, OnKeyDownTunnel, RoutingStrategies.Tunnel);

        AddHandler(DragDrop.DragEnterEvent, OnDragOver);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
        AddHandler(DragDrop.DropEvent, OnDrop);

        Waveform.SeekRequested += (_, seconds) => _ = Vm?.SeekTo(seconds);
        RewindBar.SeekRequested += (_, seconds) => _ = Vm?.SeekTo(seconds);

        if (OperatingSystem.IsMacOS())
        {
            // The top bar runs under the traffic lights, like a native toolbar.
            ExtendClientAreaToDecorationsHint = true;
            ExtendClientAreaTitleBarHeightHint = 76;
            TopBar.Padding = new Thickness(86, 12, 24, 12);
        }
    }

    private MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (Vm is { } vm) vm.PickFile = PickFileAsync;
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _frameLoop = true;
        RequestAnimationFrame(OnFrame);
    }

    protected override void OnClosed(EventArgs e)
    {
        _frameLoop = false;
        base.OnClosed(e);
    }

    private void OnFrame(TimeSpan now)
    {
        if (!_frameLoop) return;
        var dt = _lastFrame is { } last ? Math.Min(0.1, (now - last).TotalSeconds) : 0;
        _lastFrame = now;
        Vm?.OnFrame(dt);
        RequestAnimationFrame(OnFrame);
    }

    // ------------------------------------------------------------------ keyboard

    private void OnKeyDownTunnel(object? sender, KeyEventArgs e)
    {
        if (Vm is not { } vm) return;
        if (FocusManager?.GetFocusedElement() is TextBox) return;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Meta) || e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Alt)) return;
        if (FocusManager?.GetFocusedElement() is ComboBox { IsDropDownOpen: true }) return;

        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var digit = Digit(e.Key);
        var handled = e.Key switch
        {
            Key.Space => vm.HandleShortcut(Shortcut.PlayPause),
            Key.Left => vm.HandleShortcut(Shortcut.SeekBack),
            Key.Right => vm.HandleShortcut(Shortcut.SeekForward),
            Key.L => vm.HandleShortcut(Shortcut.Library),
            Key.Escape => vm.HandleShortcut(Shortcut.Close),
            _ when digit == 0 => !shift && vm.HandleShortcut(Shortcut.ClearMutesAndSolos),
            _ when digit > 0 => vm.HandleShortcut(shift ? Shortcut.Solo : Shortcut.Mute, digit),
            _ => false,
        };
        if (handled) e.Handled = true;
    }

    private static int Digit(Key key) => key switch
    {
        >= Key.D0 and <= Key.D9 => key - Key.D0,
        >= Key.NumPad0 and <= Key.NumPad9 => key - Key.NumPad0,
        _ => -1,
    };

    // ------------------------------------------------------------------ files

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.Contains(DataFormat.File))
        {
            e.DragEffects = DragDropEffects.Copy;
            if (Vm is { } vm) vm.IsDragOver = true;
        }
        else
        {
            e.DragEffects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void OnDragLeave(object? sender, DragEventArgs e)
    {
        if (Vm is { } vm) vm.IsDragOver = false;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (Vm is not { } vm) return;
        vm.IsDragOver = false;
        var paths = (e.DataTransfer.TryGetFiles() ?? [])
            .Select(f => f.TryGetLocalPath())
            .OfType<string>()
            .ToList();
        if (paths.Count > 0) _ = vm.OpenPaths(paths);
        e.Handled = true;
    }

    private async Task<string?> PickFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a song",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Audio") { Patterns = MainWindowViewModel.AudioExtensions.Select(x => "*" + x).ToList() },
                FilePickerFileTypes.All,
            ],
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    private void OnScrimPressed(object? sender, PointerPressedEventArgs e)
    {
        Vm?.CloseOverlays();
        e.Handled = true;
    }

    // ------------------------------------------------------------------ sizes

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ClientSizeProperty && _initialized) ApplySizeClass(ClientSize);
    }

    /// <summary>Picks sizes for the window: short laptop screens, the usual, large and very large displays.</summary>
    private void ApplySizeClass(Size size)
    {
        var huge = size.Width >= 2200 && size.Height >= 1200;
        var big = !huge && size.Width >= 1700 && size.Height >= 1000;
        var isShort = size.Height < 820;
        Classes.Set("narrow", size.Width < 1240);
        Classes.Set("short", isShort && !big && !huge);
        Classes.Set("big", big || huge);

        (double Scribble, double Name, double Meter, double MasterMeter, double Cap, double CapW, double Inset, double Readout,
            double ReadoutSize, double Mix, double MixText, double Side, double StripMax, double Scale) s =
            huge ? (72, 40, 18, 24, 46, 76, 23, 44, 28, 88, 23, 210, 320, 13)
            : big ? (62, 32, 16, 22, 40, 70, 20, 38, 24, 76, 20, 176, 236, 12)
            : isShort ? (46, 23, 14, 20, 30, 58, 15, 30, 18, 56, 16, 140, 214, 10.5)
            : (54, 27, 14, 20, 34, 62, 17, 32, 20, 64, 17, 150, 214, 11);

        var r = Resources;
        r["ScribbleHeight"] = s.Scribble;
        r["StripNameSize"] = s.Name;
        r["MeterWidth"] = s.Meter;
        r["MasterMeterWidth"] = s.MasterMeter;
        r["CapHeight"] = s.Cap;
        r["CapWidth"] = s.CapW;
        r["MeterInset"] = new Thickness(0, s.Inset);
        r["ReadoutHeight"] = s.Readout;
        r["ReadoutSize"] = s.ReadoutSize;
        r["MixButtonHeight"] = s.Mix;
        r["MixButtonSize"] = s.MixText;
        r["SideStripWidth"] = s.Side;
        r["StripMaxWidth"] = s.StripMax;
        r["ScaleFontSize"] = s.Scale;
    }
}
