using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Platform.Storage;
using StemSplitter.App.Localization;
using StemSplitter.Core.Platform;
using StemSplitter.ViewModels;
using StemSplitter.ViewModels.Localization;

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
        AddHandler(KeyUpEvent, OnKeyUpTunnel, RoutingStrategies.Tunnel, handledEventsToo: true);

        AddHandler(DragDrop.DragEnterEvent, OnDragOver);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
        AddHandler(DragDrop.DropEvent, OnDrop);

        Waveform.SeekRequested += (_, seconds) => { if (Vm is { } vm) Observe(vm.SeekTo(seconds), "Seeking failed.", "Main.SeekFailed"); };
        Waveform.LoopRequested += (_, loop) => { if (Vm is { } vm) Observe(vm.SetLoop(loop.Start, loop.End), "Setting the loop failed.", "Main.LoopFailed"); };
        RewindBar.SeekRequested += (_, seconds) => { if (Vm is { } vm) Observe(vm.SeekTo(seconds), "Seeking failed.", "Main.SeekFailed"); };

        // File and Help. On macOS the window's menu shows in the menu bar; elsewhere the keys and the window's own
        // controls do the same things (Ctrl+O, Ctrl+E, ? and the Shortcuts link).
        NativeMenu.SetMenu(this, BuildMenu());

        if (OperatingSystem.IsMacOS())
        {
            // The top bar runs under the traffic lights, like a native toolbar.
            ExtendClientAreaToDecorationsHint = true;
            ExtendClientAreaTitleBarHeightHint = 76;
            TopBar.Padding = new Thickness(86, 12, 24, 12);
        }
    }

    private MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    private NativeMenuItem? _exportItem;

    private NativeMenu BuildMenu()
    {
        var command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        var open = new NativeMenuItem(ViewText.Get("Menu.OpenSong")) { Gesture = new KeyGesture(Key.O, command) };
        open.Click += (_, _) => { if (Vm is { } vm) vm.ChooseFileCommand.Execute(null); };
        _exportItem = new NativeMenuItem(ViewText.Get("Menu.ExportStems")) { Gesture = new KeyGesture(Key.E, command), IsEnabled = false };
        _exportItem.Click += (_, _) => Vm?.ExportCurrent();

        var shortcuts = new NativeMenuItem(ViewText.Get("Menu.KeyboardShortcuts"));
        shortcuts.Click += (_, _) => Vm?.Shortcuts.Open();
        var guide = new NativeMenuItem(ViewText.Get("Menu.Guide"));
        guide.Click += (_, _) => { if (Vm is { } vm) Observe(vm.OpenGuide(), "Opening the guide failed.", "Main.GuideFailed"); };
        var benchmark = new NativeMenuItem(ViewText.Get("Menu.RunBenchmark"));
        benchmark.Click += (_, _) => ShowBenchmark();

        return new NativeMenu
        {
            new NativeMenuItem(ViewText.Get("Menu.File")) { Menu = new NativeMenu { open, _exportItem } },
            new NativeMenuItem(ViewText.Get("Menu.Help")) { Menu = new NativeMenu { shortcuts, guide, new NativeMenuItemSeparator(), benchmark } },
        };
    }

    /// <summary>File > Export Stems… is enabled only once the open song is fully separated; its tooltip says why not.</summary>
    private void UpdateExportItem()
    {
        if (_exportItem is null || Vm is not { } vm) return;
        _exportItem.IsEnabled = vm.CanExportCurrent;
        _exportItem.ToolTip = vm.ExportCurrentTip;
    }

    private Views.BenchmarkWindow? _benchmark;

    /// <summary>Opens the benchmark window, or brings it to the front when it is already open.</summary>
    public void ShowBenchmark()
    {
        if (Vm is not { } vm) return;
        if (_benchmark is { } open) { open.Activate(); return; }
        _benchmark = new Views.BenchmarkWindow { DataContext = vm.Benchmark };
        _benchmark.Closed += (_, _) => _benchmark = null;
        _benchmark.Show(this);
    }

    /// <summary>
    /// Where a failure the window caught is written down (the app's crash log). The window says so in the alert bar
    /// itself. Null when there is no crash log (tests).
    /// </summary>
    public Action<string, Exception>? ReportFailure { get; set; }

    /// <summary>
    /// Runs work the window starts and does not wait for, so a failure in it is shown and written down, not lost.
    /// <paramref name="what"/> goes to the crash log (English); <paramref name="shownKey"/> is the alert's sentence in the
    /// views' catalog, with the reason as <c>{0}</c>.
    /// </summary>
    private void Observe(Task work, string what, string shownKey)
    {
        work.ContinueWith(t =>
        {
            var ex = t.Exception!.GetBaseException();
            ReportFailure?.Invoke(what, ex);
            Vm?.ShowError(ViewText.Format(shownKey, UiText.Core(ex.Message)));
        }, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.FromCurrentSynchronizationContext());
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (Vm is { } vm)
        {
            vm.PickFile = PickFileAsync;
            vm.Export.PickFolder = PickFolderAsync;
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(MainWindowViewModel.CanExportCurrent) or nameof(MainWindowViewModel.ExportCurrentTip)) UpdateExportItem();
            };
            UpdateExportItem();
        }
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

    private bool _tapHeld;

    // A held T repeats; only the first press is a tap.
    private bool HandleTap(MainWindowViewModel vm)
    {
        if (_tapHeld) return true;
        _tapHeld = true;
        return vm.HandleShortcut(Shortcut.TapTempo);
    }

    private void OnKeyUpTunnel(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.T) _tapHeld = false;
    }

    private void OnBpmLostFocus(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm && sender is TextBox box) Observe(vm.SetCountInBpmFromText(box.Text), "Setting the tempo failed.", "Main.CountInFailed");
    }

    private void OnBpmKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Vm is not { } vm || sender is not TextBox box) return;
        Observe(vm.SetCountInBpmFromText(box.Text), "Setting the tempo failed.", "Main.CountInFailed");
        e.Handled = true;
    }

    private void OnKeyDownTunnel(object? sender, KeyEventArgs e)
    {
        if (Vm is not { } vm) return;
        if (FocusManager?.GetFocusedElement() is TextBox) return;
        // Windows and Linux have no menu bar, so the window takes the File menu's keys itself (macOS's menu does there).
        if (!OperatingSystem.IsMacOS() && e.KeyModifiers == KeyModifiers.Control)
        {
            if (e.Key == Key.O) { vm.ChooseFileCommand.Execute(null); e.Handled = true; }
            else if (e.Key == Key.E) { e.Handled = vm.HandleShortcut(Shortcut.ExportStems); }
            return;
        }
        if (e.KeyModifiers.HasFlag(KeyModifiers.Meta) || e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Alt)) return;
        // An open list (a device selector) has the keys: Esc closes the list, not the sheet under it, and digits and
        // arrows act on the list, not the mixer.
        if (InOpenDropDown(FocusManager?.GetFocusedElement())) return;

        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (e.KeySymbol == "?") { if (vm.HandleShortcut(Shortcut.ShowShortcuts)) e.Handled = true; return; }
        var digit = Digit(e.Key);
        var handled = e.Key switch
        {
            Key.Space => vm.HandleShortcut(Shortcut.PlayPause),
            Key.Left => vm.HandleShortcut(Shortcut.SeekBack),
            Key.Right => vm.HandleShortcut(Shortcut.SeekForward),
            Key.OemMinus or Key.Subtract => !shift && vm.HandleShortcut(Shortcut.Slower),
            Key.OemPlus or Key.Add => vm.HandleShortcut(Shortcut.Faster),
            Key.OemOpenBrackets when !shift => vm.HandleShortcut(Shortcut.TransposeDown),
            Key.OemCloseBrackets when !shift => vm.HandleShortcut(Shortcut.TransposeUp),
            Key.L => vm.HandleShortcut(Shortcut.Library),
            Key.I when !shift => vm.HandleShortcut(Shortcut.LoopStart),
            Key.O when !shift => vm.HandleShortcut(Shortcut.LoopEnd),
            Key.R => vm.HandleShortcut(shift ? Shortcut.LoopClear : Shortcut.LoopToggle),
            Key.C when !shift => vm.HandleShortcut(Shortcut.CountInToggle),
            Key.T when !shift => HandleTap(vm),
            Key.Escape => vm.HandleShortcut(Shortcut.Close),
            _ when digit == 0 => !shift && vm.HandleShortcut(Shortcut.ClearMutesAndSolos),
            _ when digit > 0 => vm.HandleShortcut(shift ? Shortcut.Solo : Shortcut.Mute, digit),
            _ => false,
        };
        if (handled) e.Handled = true;
    }

    private static bool InOpenDropDown(object? focused)
    {
        for (var e = focused as ILogical; e is not null; e = e.LogicalParent)
        {
            if (e is ComboBox { IsDropDownOpen: true }) return true;
        }
        return false;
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
        e.Handled = true;
        // This runs inside a callback from the OS: an exception escaping here would stop the event loop and close the
        // app. Whatever was dropped (a file promise from another app, an item with no local path), say so and carry on.
        List<string> paths;
        try
        {
            paths = DroppedPaths(e.DataTransfer);
        }
        catch (Exception ex)
        {
            vm.ShowError(ViewText.Format("Main.DropUnreadable", UiText.Core(ex.Message)));
            ReportFailure?.Invoke("Reading a drop failed.", ex);
            return;
        }
        if (paths.Count == 0)
        {
            vm.ShowError(ViewText.Format("Main.DropNoFile", UiText.Core(PlatformWording.FileManager(PlatformWording.Current))));
            return;
        }
        Observe(vm.OpenPaths(paths), "Opening a dropped file failed.", "Main.DropFailed");
    }

    /// <summary>The local paths of the files in a drop; items with no local path are left out.</summary>
    public static List<string> DroppedPaths(IDataTransfer data)
    {
        var paths = new List<string>();
        foreach (var item in data.TryGetFiles() ?? [])
        {
            if (item.TryGetLocalPath() is { } path) paths.Add(path);
        }
        return paths;
    }

    private async Task<string?> PickFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = ViewText.Get("Main.PickerTitle"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(ViewText.Get("Main.PickerAudioFiles")) { Patterns = MainWindowViewModel.AudioExtensions.Select(x => "*" + x).ToList() },
                FilePickerFileTypes.All,
            ],
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    private async Task<string?> PickFolderAsync(string start)
    {
        var options = new FolderPickerOpenOptions { Title = ViewText.Get("Export.PickFolder"), AllowMultiple = false };
        if (Directory.Exists(start)) options.SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(start);
        var folders = await StorageProvider.OpenFolderPickerAsync(options);
        return folders.FirstOrDefault()?.TryGetLocalPath();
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
