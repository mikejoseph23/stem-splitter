#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using StemSplitter.App.Views;
using StemSplitter.Core.Platform;
using StemSplitter.ViewModels;

namespace StemSplitter.App.Tests;

/// <summary>
/// The 2.0.1 surfaces as a user meets them: the device line in place of the shortcut bar, the shortcuts sheet, the
/// Export sheet, a library song's right-click menu, settings panes, and app icons in the Live audio drawer. Images are
/// written when <c>STEM_GALLERY_DIR</c> is set.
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
        Assert.Equal(3, items.Count);
        Assert.Equal("Export Stems…", items[0]);
        Assert.StartsWith("Show in ", items[1]);
        Assert.Equal("Delete", items[2]);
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
}
