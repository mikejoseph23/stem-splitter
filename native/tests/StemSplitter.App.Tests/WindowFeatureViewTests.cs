#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using StemSplitter.App.Controls;
using StemSplitter.App.Views;
using StemSplitter.Core.Platform;
using StemSplitter.ViewModels;
using StemSplitter.ViewModels.Display;
using StemSplitter.ViewModels.State;

namespace StemSplitter.App.Tests;

/// <summary>
/// The 2.0.1 surfaces as a user meets them: the device line in place of the shortcut bar, the shortcuts sheet, the
/// Export sheet, a library song's right-click menu, settings panes, and app icons in the Live audio drawer; and 2.1.0's
/// (B8): the grid marks, the Practice menus, the loop keys and snapping drags, and the loop and count-in buttons with
/// what they lost. Images are written when <c>STEM_GALLERY_DIR</c> is set.
/// </summary>
public class WindowFeatureViewTests
{
    private static void Shot(UiHarness ui, string name)
    {
        if (Environment.GetEnvironmentVariable("STEM_GALLERY_DIR") is { Length: > 0 } dir) ui.Save(Path.Combine(dir, name + ".png"));
        else ui.Pump();
    }

    private sealed class BrowserShell : IShellIntegration
    {
        public List<Uri> Opened { get; } = [];
        public Capability Availability => Capability.Yes;
        public Task RevealFileAsync(string path, CancellationToken ct = default) => Task.CompletedTask;
        public Task OpenUrlAsync(Uri url, CancellationToken ct = default) { Opened.Add(url); return Task.CompletedTask; }
    }

    private static WindowServices Services(IShellIntegration? shell = null) => new()
    {
        Shell = shell,
        AppIcons = new DemoAppIcons(),
        M4a = Capability.Yes,
        M4aBitsPerSecond = 256_000,
        ExportFolder = Path.Combine("/Users/me/Music", "Stem Splitter"),
    };

    private static void Click(UiHarness ui, Control target)
    {
        var p = ui.CenterOf(target);
        ui.Window.MouseDown(p, MouseButton.Left);
        ui.Window.MouseUp(p, MouseButton.Left);
        ui.Pump();
    }

    private static async Task<UiHarness> Separated()
    {
        var ui = new UiHarness(services: Services());
        await ui.Vm.InitializeAsync();
        await ui.Vm.OpenPath("/music/Practice Track.mp3");
        ui.Advance(400, step: 5);
        ui.Settle();
        return ui;
    }

    [AvaloniaFact]
    public async Task The_bottom_line_names_the_devices_opens_audio_settings_and_has_the_shortcuts_link()
    {
        var ui = await Separated();
        Assert.Null(ui.Window.FindControl<Border>("Legend"));
        var line = ui.Find<Button>("DeviceLine");
        Assert.True(line.IsVisible);
        Assert.Equal(ui.Vm.OutputDeviceName, ui.Find<TextBlock>("OutputDeviceText").Text);
        Shot(ui, "201-device-line");

        Click(ui, line);
        ui.Settle(0.3);
        Assert.True(ui.Vm.Settings.IsOpen);
        Assert.True(ui.Vm.Settings.IsAudioPane);
        Assert.True(ui.Find<SettingsSheet>("SettingsSheet").FindControl<StackPanel>("AudioPane")!.IsVisible);
        Shot(ui, "201-settings-audio");
        await ui.Vm.Settings.Close();
        ui.Settle(0.3);

        Click(ui, ui.Find<Button>("ShortcutsLink"));
        Assert.True(ui.Vm.Shortcuts.IsOpen);
    }

    [AvaloniaFact]
    public async Task Question_mark_opens_the_shortcuts_sheet_in_four_groups_and_Esc_closes_it()
    {
        var ui = await Separated();
        ui.Window.KeyPress(Key.OemQuestion, RawInputModifiers.Shift, PhysicalKey.Slash, "?");
        ui.Settle(0.3);
        Assert.True(ui.Vm.Shortcuts.IsOpen);
        var sheet = ui.Find<ShortcutsSheet>("ShortcutsSheet");
        Assert.True(sheet.IsVisible);
        var titles = sheet.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("Playback", titles);
        Assert.Contains("Loop and tempo", titles);
        Assert.Contains("Mixer", titles);
        Assert.Contains("Window", titles);
        Shot(ui, "201-shortcuts");

        ui.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        ui.Pump();
        Assert.False(ui.Vm.Shortcuts.IsOpen);
    }

    [AvaloniaFact]
    public async Task The_export_sheet_shows_format_stems_folder_and_size()
    {
        var ui = await Separated();
        ui.Vm.ExportCurrent();
        ui.Settle(0.3);
        var sheet = ui.Find<ExportSheet>("ExportSheet");
        Assert.True(sheet.IsVisible);
        Assert.Equal(4, sheet.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().Count(t => t.IsChecked == true));
        Assert.Equal("Music › Stem Splitter › Practice Track", sheet.FindControl<TextBlock>("ExportFolder")!.Text);
        Assert.StartsWith("4 files, about ", sheet.FindControl<TextBlock>("ExportSize")!.Text);
        Assert.True(sheet.FindControl<Button>("FormatM4a")!.IsEnabled);
        Shot(ui, "201-export");

        await ui.Vm.Export.ExportCommand.ExecuteAsync(null);
        ui.Settle(0.3);
        Assert.True(sheet.FindControl<Button>("ExportShowInFolder")!.IsVisible);
        Shot(ui, "201-export-done");
    }

    [AvaloniaFact]
    public async Task One_mixed_file_shows_its_name_over_the_size_and_a_long_title_is_cut_before_what_was_left_out()
    {
        var ui = await Separated();
        ui.Vm.ExportCurrent();
        ui.Settle(0.3);
        var sheet = ui.Find<ExportSheet>("ExportSheet");
        T Part<T>(string name) where T : Control => sheet.FindControl<T>(name)!;
        Assert.Contains("on", Part<Button>("FilesSeparate").Classes);
        Assert.False(Part<Grid>("MixedName").IsVisible);

        Click(ui, Part<Button>("FilesMixed"));
        ui.Vm.Export.Stems[3].IsOn = false;
        ui.Pump();
        Assert.Contains("on", Part<Button>("FilesMixed").Classes);
        Assert.True(Part<Grid>("MixedName").IsVisible);
        Assert.Equal("Practice Track", Part<TextBlock>("MixedNameStart").Text);
        Assert.Equal(" (no vocals).wav", Part<TextBlock>("MixedNameEnding").Text);
        Shot(ui, "export-mixed");
        await ui.Vm.Export.ExportCommand.ExecuteAsync(null);
        ui.Settle(0.3);
        Assert.Equal("Mixed file saved in Practice Track.", Part<TextBlock>("ExportDoneText").Text);
        Shot(ui, "export-mixed-done");

        ui.Vm.Export.Open(ui.Mock.Current.Track! with { Title = "A Very Long Title That Goes On and On, Recorded Live at the End of the World (Remastered)" });
        ui.Vm.Export.ChooseFiles("mixed");
        ui.Vm.Export.Stems[1].IsOn = ui.Vm.Export.Stems[3].IsOn = false;
        ui.Pump();
        var ending = Part<TextBlock>("MixedNameEnding");
        Assert.Equal(" (no bass or vocals).wav", ending.Text);
        Assert.True(ending.Bounds.Width + 0.5 >= ending.DesiredSize.Width);
        double right = ending.TranslatePoint(new Point(ending.Bounds.Width, 0), sheet)!.Value.X;
        Assert.True(right <= Part<Button>("ExportCancel").TranslatePoint(default, sheet)!.Value.X, "the name runs under Cancel");
        Assert.True(Part<TextBlock>("MixedNameStart").Bounds.Width > 20);
        var folder = Part<TextBlock>("ExportFolder");
        Assert.True(folder.TranslatePoint(new Point(folder.Bounds.Width, 0), sheet)!.Value.X <= Part<Button>("ChooseFolder").TranslatePoint(default, sheet)!.Value.X, "the folder runs under Choose");
        Shot(ui, "export-mixed-long-title");
    }

    [AvaloniaFact]
    public async Task Without_ffmpeg_the_MP3_button_shows_the_guide_in_place_of_the_export_sheet()
    {
        var ui = await Separated();
        ui.Mock.Scenario.FFmpegMissing = true;
        ui.Vm.ExportCurrent();
        ui.Settle(0.3);
        var sheet = ui.Find<ExportSheet>("ExportSheet");
        var guide = ui.Find<FfmpegGuideSheet>("FfmpegGuideSheet");
        Click(ui, sheet.FindControl<Button>("FormatMp3")!);
        ui.Settle(0.3);
        Assert.True(guide.IsVisible);
        Assert.False(sheet.IsVisible);
        Assert.True(guide.FindControl<TextBlock>("GuideExportTitle")!.IsVisible);
        Assert.False(guide.FindControl<TextBlock>("GuideTitle")!.IsVisible);
        Assert.True(guide.FindControl<Button>("GuideHomebrew")!.IsVisible);
        Shot(ui, "export-mp3-guide");

        ui.Mock.Scenario.FFmpegMissing = false;
        Click(ui, guide.FindControl<Button>("GuideCheckAgain")!);
        ui.Settle(0.3);
        Assert.False(guide.IsVisible);
        Assert.True(sheet.IsVisible);
        Assert.Contains("on", sheet.FindControl<Button>("FormatMp3")!.Classes);
        Shot(ui, "export-mp3");
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    [InlineData("de")]
    [InlineData("fr")]
    [InlineData("es")]
    [InlineData("ja")]
    [InlineData("zh-Hans")]
    public async Task The_export_sheets_words_fit_in_every_language(string lang)
    {
        var before = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(lang);
            var ui = await Separated();
            ui.Vm.ExportCurrent();
            ui.Vm.Export.ChooseFiles("mixed");
            ui.Vm.Export.Stems[3].IsOn = false;
            ui.Settle(0.3);
            Shot(ui, "export-mixed-" + lang);
            var sheet = ui.Find<ExportSheet>("ExportSheet").FindControl<Border>("Sheet")!;
            foreach (var text in sheet.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)))
            {
                double right = text.TranslatePoint(new Point(text.Bounds.Width, 0), sheet)!.Value.X;
                Assert.True(right <= sheet.Bounds.Width - 27, $"{lang}: '{text.Text}' runs out of the sheet");
                if (text.TextWrapping == Avalonia.Media.TextWrapping.Wrap) continue; // notes wrap on purpose
                using var line = new Avalonia.Media.TextFormatting.TextLayout(text.Text, new Avalonia.Media.Typeface(text.FontFamily, text.FontStyle, text.FontWeight), text.FontSize, null);
                double room = text.Bounds.Width - text.Padding.Left - text.Padding.Right;
                Assert.True(room + 1 >= line.Width, $"{lang}: '{text.Text}' is cut ({room:0} of {line.Width:0})");
            }
        }
        finally { System.Globalization.CultureInfo.CurrentUICulture = before; }
    }

    [AvaloniaFact]
    public async Task A_library_song_has_a_right_click_menu_and_keeps_its_trash_can()
    {
        var ui = await Separated();
        await ui.Vm.Library.Toggle();
        ui.Settle();
        var drawer = ui.Find<LibraryDrawer>("LibraryDrawer");
        var row = drawer.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("libitem"));
        var menu = row.ContextMenu!;
        menu.Open(row);
        ui.Settle(0.3);
        Shot(ui, "201-library-menu");
        var items = menu.Items.OfType<MenuItem>().Select(m => m.Header as string).ToList();
        Assert.Equal(4, items.Count);
        Assert.Equal("Keep", items[0]);
        Assert.Equal("Export Stems…", items[1]);
        Assert.StartsWith("Show in ", items[2]);
        Assert.Equal("Delete", items[3]);
        Assert.Contains(row.GetVisualDescendants().OfType<Button>(), b => b.Classes.Contains("delete"));
        menu.Close();
    }

    [AvaloniaFact]
    public async Task Apps_in_the_Live_audio_drawer_show_their_icons()
    {
        var ui = new UiHarness(services: Services());
        await ui.Vm.InitializeAsync();
        await ui.Vm.Live.OpenPicker();
        ui.Settle();
        var picker = ui.Find<SourcePicker>("SourcePicker");
        var icons = picker.GetVisualDescendants().OfType<Image>().Where(i => i.Name == "AppIcon" && i.IsVisible).ToList();
        Assert.Equal(ui.Vm.Live.Apps.Count + ui.Vm.Live.IdleApps.Count, icons.Count);
        Assert.All(icons, i => Assert.NotNull(i.Source));
        Shot(ui, "201-live-audio-icons");
    }

    [AvaloniaFact]
    public async Task Settings_opens_on_General_with_a_sidebar_and_no_Done_button()
    {
        var ui = new UiHarness(services: Services());
        await ui.Vm.InitializeAsync();
        await ui.Vm.Settings.Open();
        ui.Settle();
        var sheet = ui.Find<SettingsSheet>("SettingsSheet");
        Assert.True(sheet.FindControl<StackPanel>("GeneralPane")!.IsVisible);
        Assert.False(sheet.FindControl<StackPanel>("ModelPane")!.IsVisible);
        Assert.False(sheet.FindControl<Button>("SettingsDone")!.IsEffectivelyVisible);
        Shot(ui, "201-settings-general");
        ui.Vm.Settings.ShowPaneCommand.Execute(SettingsPane.ModelAndSongs);
        ui.Settle(0.3);
        Assert.True(sheet.FindControl<StackPanel>("ModelPane")!.IsVisible);
        Shot(ui, "201-settings-model");
    }

    [AvaloniaFact]
    public async Task The_guide_opens_from_the_shortcuts_sheet_and_from_Settings_General_on_every_OS()
    {
        var shell = new BrowserShell();
        var ui = new UiHarness(services: Services(shell));
        await ui.Vm.InitializeAsync();
        ui.Vm.Shortcuts.Open();
        ui.Settle(0.3);
        Click(ui, ui.Find<ShortcutsSheet>("ShortcutsSheet").FindControl<Button>("ShortcutsGuideLink")!);
        ui.Vm.Shortcuts.Close();
        await ui.Vm.Settings.Open();
        ui.Settle(0.3);
        Click(ui, ui.Find<SettingsSheet>("SettingsSheet").FindControl<Button>("SettingsGuideLink")!);
        Assert.Equal([MainWindowViewModel.GuideUrl, MainWindowViewModel.GuideUrl], shell.Opened);
    }

    // ---------------------------------------------------------------- 2.1.0: grid, loops, Practice

    private static async Task<UiHarness> WithGrid()
    {
        var ui = await Separated();
        await ui.Vm.GridFetch;
        ui.Pump();
        return ui;
    }

    [AvaloniaFact]
    public async Task The_waveform_marks_groups_of_bars_once_and_keeps_a_paused_redraw_cheap()
    {
        var ui = await WithGrid();
        var wave = ui.Find<WaveformControl>("Waveform");
        Assert.Same(ui.Vm.BeatGrid, wave.Grid);
        var marks = wave.DrawnMarks;
        Assert.NotEmpty(marks);
        Assert.Contains(marks, m => m.Major);
        var duration = ui.Mock.Current.Duration;
        Assert.All(marks.Zip(marks.Skip(1)), p => Assert.True((p.Second.Seconds - p.First.Seconds) / duration * wave.Bounds.Width >= BeatGuide.MinMarkSpacing - 0.01));

        // Paused frames redraw nothing new: the marks' geometry is built once per grid and size.
        var builds = wave.MarkBuilds;
        ui.Advance(1);
        ui.Settle(0.2);
        Assert.Equal(builds, wave.MarkBuilds);
        await ui.Vm.NudgeLater(); // a new grid: built again
        await ui.Vm.GridFetch;
        ui.Settle(0.2);
        Assert.Equal(builds + 1, wave.MarkBuilds);
        Shot(ui, "210-grid-marks");
    }

    [AvaloniaFact]
    public async Task The_Practice_menu_sits_between_File_and_Help_and_the_waveform_menu_is_the_same_list()
    {
        var ui = await WithGrid();
        var bar = NativeMenu.GetMenu(ui.Window)!;
        var tops = bar.Items.OfType<NativeMenuItem>().ToList();
        Assert.Equal(["File", "Practice", "Help"], tops.Select(m => m.Header));
        var practice = tops[1].Menu!.Items.OfType<NativeMenuItem>().Where(i => i is not NativeMenuItemSeparator).ToList();
        Assert.Equal(ui.Vm.PracticeItems.Select(i => i.Header), practice.Select(m => m.Header));
        Assert.Equal(new KeyGesture(Key.D4, KeyModifiers.Meta), practice.Single(m => m.Header == "Loop 4 Bars").Gesture);
        Assert.Equal(new KeyGesture(Key.OemComma, KeyModifiers.Shift), practice.Single(m => m.Header == "Halve Loop").Gesture);
        Assert.Equal(MenuItemToggleType.Radio, practice.Single(m => m.Header == "Snap to Bars").ToggleType);
        Assert.True(practice.Single(m => m.Header == "Snap to Beats").IsChecked);
        Assert.False(practice.Single(m => m.Header == "Halve Loop").IsEnabled); // no loop yet
        Assert.Equal(3, tops[1].Menu!.Items.OfType<NativeMenuItemSeparator>().Count());

        ((INativeMenuItemExporterEventsImplBridge)practice.Single(m => m.Header == "Loop 4 Bars")).RaiseClicked();
        ui.Pump();
        Assert.Equal("4 bars", ui.Find<TextBlock>("LoopText").Text);
        Assert.True(practice.Single(m => m.Header == "Halve Loop").IsEnabled);

        // The right-click menu: no reason line while everything works, the same items, the keys shown.
        var wave = ui.Find<WaveformControl>("Waveform");
        var menu = wave.ContextMenu!;
        menu.Open(wave);
        ui.Settle(0.3);
        Shot(ui, "210-waveform-menu");
        var items = menu.Items.OfType<MenuItem>().Where(m => (m.Header as string) != "-").ToList();
        Assert.False(items[0].IsVisible); // the reason line
        Assert.Equal(ui.Vm.PracticeItems.Select(i => i.Header), items.Skip(1).Select(m => m.Header as string));
        Assert.NotNull(items.Single(m => (m.Header as string) == "Move Loop Forward").InputGesture);
        menu.Close();
    }

    [AvaloniaFact]
    public async Task With_no_steady_beat_the_waveform_menu_says_why_the_presets_are_dimmed()
    {
        var ui = new UiHarness(services: Services(), scenario: new ViewModels.Mock.MockScenario { NoSteadyBeat = true });
        await ui.Vm.InitializeAsync();
        await ui.Vm.OpenPath("/music/Practice Track.mp3");
        ui.Advance(20, step: 5);
        await ui.Vm.GridFetch;
        ui.Pump();
        var wave = ui.Find<WaveformControl>("Waveform");
        Assert.Empty(wave.DrawnMarks);
        var menu = wave.ContextMenu!;
        menu.Open(wave);
        ui.Settle(0.3);
        Shot(ui, "210-waveform-menu-no-grid");
        var items = menu.Items.OfType<MenuItem>().ToList();
        Assert.True(items[0].IsVisible);
        Assert.Equal("No steady beat found. Loops follow your marks.", items[0].Header);
        Assert.False(items.Single(m => (m.Header as string) == "Loop 1 Bar").IsEffectivelyEnabled);
        menu.Close();
    }

    [AvaloniaFact]
    public async Task Comma_and_period_move_the_loop_Shift_halves_and_doubles_and_Option_I_sets_an_edge_off_the_beat()
    {
        var ui = await WithGrid();
        await ui.Vm.SeekTo(10.2);
        await ui.Vm.LoopBars(4);
        ui.Pump();
        var start = ui.Mock.Current.Loop!.Start;

        ui.Window.KeyPress(Key.OemPeriod, RawInputModifiers.None, PhysicalKey.Period, ".");
        ui.Pump();
        Assert.Equal(start + 8, ui.Mock.Current.Loop!.Start, 3);
        ui.Window.KeyPress(Key.OemComma, RawInputModifiers.None, PhysicalKey.Comma, ",");
        ui.Pump();
        Assert.Equal(start, ui.Mock.Current.Loop!.Start, 3);
        ui.Window.KeyPress(Key.OemComma, RawInputModifiers.Shift, PhysicalKey.Comma, "<");
        ui.Pump();
        Assert.Equal(2, ui.Mock.Current.Loop!.Bars);
        ui.Window.KeyPress(Key.OemPeriod, RawInputModifiers.Shift, PhysicalKey.Period, ">");
        ui.Pump();
        Assert.Equal(4, ui.Mock.Current.Loop!.Bars);
        Assert.Equal("4 bars", ui.Find<TextBlock>("LoopText").Text);

        // French AZERTY: the period is Shift with the semicolon key, and < has its own key; what the key types decides.
        ui.Window.KeyPress(Key.OemPeriod, RawInputModifiers.Shift, PhysicalKey.Comma, ".");
        ui.Pump();
        Assert.Equal(start + 8, ui.Mock.Current.Loop!.Start, 3);
        Assert.Equal(4, ui.Mock.Current.Loop!.Bars);
        ui.Window.KeyPress(Key.Oem102, RawInputModifiers.None, PhysicalKey.IntlBackslash, "<");
        ui.Pump();
        Assert.Equal(2, ui.Mock.Current.Loop!.Bars);
        ui.Window.KeyPress(Key.Oem102, RawInputModifiers.Shift, PhysicalKey.IntlBackslash, ">");
        ui.Pump();
        Assert.Equal(4, ui.Mock.Current.Loop!.Bars);
        ui.Window.KeyPress(Key.OemComma, RawInputModifiers.None, PhysicalKey.M, ",");
        ui.Pump();
        Assert.Equal(start, ui.Mock.Current.Loop!.Start, 3);

        await ui.Vm.SeekTo(12.3);
        ui.Window.KeyPress(Key.I, RawInputModifiers.Alt, PhysicalKey.I, "ˆ");
        ui.Pump();
        Assert.Equal(12.3, ui.Mock.Current.Loop!.Start, 3);
        Assert.Equal(LoopSnap.Off, ui.Mock.Current.Loop.Snap);
        Assert.Equal("0:12 to 0:17", ui.Find<TextBlock>("LoopText").Text);
    }

    [AvaloniaFact]
    public async Task A_drag_snaps_its_edges_and_with_Option_held_the_edge_follows_the_pointer()
    {
        var ui = await WithGrid();
        var wave = ui.Find<WaveformControl>("Waveform");
        var duration = ui.Mock.Current.Duration;
        Point At(double seconds) => wave.TranslatePoint(new Point(wave.Bounds.Width * seconds / duration, wave.Bounds.Height / 2), ui.Window)!.Value;

        ui.Window.MouseDown(At(20.2), MouseButton.Left, RawInputModifiers.Shift);
        ui.Window.MouseMove(At(28.1), RawInputModifiers.Shift | RawInputModifiers.LeftMouseButton);
        Shot(ui, "210-drag-readout");
        ui.Window.MouseUp(At(28.1), MouseButton.Left, RawInputModifiers.Shift);
        ui.Pump();
        var loop = ui.Mock.Current.Loop!;
        Assert.Equal(LoopSnap.Beat, loop.Snap);
        Assert.Equal(ui.Vm.SnapPreview(loop.Start, false), loop.Start, 4); // already on the grid

        // Option held: the end goes exactly where the pointer lets go.
        var end = wave.TranslatePoint(new Point(wave.Bounds.Width * loop.End / duration, wave.Bounds.Height / 2), ui.Window)!.Value;
        ui.Window.MouseDown(end, MouseButton.Left, RawInputModifiers.Alt);
        ui.Window.MouseMove(At(33.37), RawInputModifiers.Alt | RawInputModifiers.LeftMouseButton);
        ui.Window.MouseUp(At(33.37), MouseButton.Left, RawInputModifiers.Alt);
        ui.Pump();
        Assert.Equal(loop.Start, ui.Mock.Current.Loop!.Start, 6);
        Assert.Equal(LoopSnap.Off, ui.Mock.Current.Loop.Snap);
        Assert.Equal(33.37, ui.Mock.Current.Loop.End, 0.05);
    }

    [AvaloniaFact]
    public async Task The_loop_has_no_clear_button_and_the_count_in_button_shows_the_tempo_alone()
    {
        var ui = await WithGrid();
        Assert.Null(ui.Window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "LoopClearButton"));
        Assert.Null(ui.Window.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(b => b.Name == "TempoBadgeCaption"));
        Assert.Equal("120", ui.Find<TextBlock>("TempoBadgeNumber").Text);

        // A restored loop comes back turned off: the button and the band are dim until R.
        await ui.Vm.LoopBars(2);
        await ui.Vm.ToggleLoop();
        ui.Pump();
        Assert.DoesNotContain("on", ui.Find<Button>("LoopButton").Classes);
        Assert.False(ui.Find<WaveformControl>("Waveform").IsLoopOn);
        Assert.EndsWith(", 2 bars.", ui.Vm.LoopTimesText);
    }

    [AvaloniaFact]
    public async Task A_right_click_on_the_speed_readout_or_the_Practice_menu_opens_the_trainer_and_Esc_closes_it()
    {
        var ui = await WithGrid();
        await ui.Vm.SeekTo(10.2);
        await ui.Vm.LoopBars(4);
        ui.Pump();

        // A right-click arrives as a context request (the headless platform does not turn a right button into one).
        var readout = ui.Find<Button>("SpeedReadout");
        readout.RaiseEvent(new ContextRequestedEventArgs());
        ui.Pump();
        Assert.True(ui.Vm.Trainer.IsOpen);
        Assert.True(ui.Find<SpeedTrainerSheet>("SpeedTrainerSheet").IsVisible);
        Assert.Equal(100, StemSplitter.Core.Player.PlaybackSpeed.ToPercent(ui.Mock.Current.Speed)); // the right-click did not reset anything
        ui.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        ui.Pump();
        Assert.False(ui.Vm.Trainer.IsOpen);

        var bar = NativeMenu.GetMenu(ui.Window)!;
        var practice = bar.Items.OfType<NativeMenuItem>().Single(m => m.Header == "Practice").Menu!.Items.OfType<NativeMenuItem>();
        ((INativeMenuItemExporterEventsImplBridge)practice.Single(m => m.Header == "Speed Trainer…")).RaiseClicked();
        ui.Pump();
        Assert.True(ui.Vm.Trainer.IsOpen);

        // Start, then a click on the number stops the trainer and the mark goes; the speed stays.
        Click(ui, ui.Find<SpeedTrainerSheet>("SpeedTrainerSheet").FindControl<Button>("TrainerStart")!);
        Assert.False(ui.Vm.Trainer.IsOpen);
        Assert.True(ui.Find<StrokeIcon>("TrainerMark").IsEffectivelyVisible);
        Assert.Equal("Stop the speed trainer", Avalonia.Automation.AutomationProperties.GetName(readout));
        Click(ui, readout);
        Assert.False(ui.Vm.IsTraining);
        Assert.False(ui.Find<StrokeIcon>("TrainerMark").IsEffectivelyVisible);
        Assert.Equal(70, StemSplitter.Core.Player.PlaybackSpeed.ToPercent(ui.Mock.Current.Speed));
        Assert.Equal("Normal speed", Avalonia.Automation.AutomationProperties.GetName(readout));
    }

    [AvaloniaFact]
    public async Task The_tempo_popovers_half_and_double_light_from_the_snapshots_factor()
    {
        var ui = await WithGrid();
        await ui.Vm.HalfTempo();
        ui.Pump();
        Assert.Contains("on", ui.Find<Button>("CountInButton").Flyout is Flyout f ? LitAfterShow(ui, f, "HalfTempoButton") : []);
        ui.Mock.ExecuteAsync("tempo.set", System.Text.Json.JsonSerializer.SerializeToElement(new { factor = "double" }), null, default).GetAwaiter().GetResult();
        ui.Advance(0.1);
        Assert.True(ui.Vm.IsTempoDoubled); // set elsewhere (the CLI): the popover follows
        Assert.False(ui.Vm.IsTempoHalved);
    }

    private static IEnumerable<string> LitAfterShow(UiHarness ui, Flyout flyout, string name)
    {
        flyout.ShowAt(ui.Find<Button>("CountInButton"));
        ui.Pump();
        var button = Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants((Control)flyout.Content!).OfType<Button>().First(c => c.Name == name);
        var classes = button.Classes.ToList();
        flyout.Hide();
        return classes;
    }
}
