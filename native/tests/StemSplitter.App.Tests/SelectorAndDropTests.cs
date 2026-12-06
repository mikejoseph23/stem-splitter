#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using StemSplitter.App.Controls;
using StemSplitter.App.Views;
using StemSplitter.ViewModels;
using StemSplitter.ViewModels.Commands;

namespace StemSplitter.App.Tests;

/// <summary>
/// The device selectors (the app's own list, opened in the window, keys going to the list while it is open), the drop
/// path surviving whatever is dropped, and the crash log.
/// </summary>
public class SelectorAndDropTests
{
    private static async Task<(UiHarness Ui, ComboBox Output)> SettingsOpen()
    {
        var ui = new UiHarness();
        await ui.Vm.Settings.OpenAt(SettingsPane.Audio);
        ui.Settle(0.3);
        var output = ui.Find<SettingsSheet>("SettingsSheet").GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "OutputCombo");
        output.BringIntoView();
        ui.Settle(0.1);
        return (ui, output);
    }

    private static void Click(UiHarness ui, Visual target)
    {
        var p = ui.CenterOf(target);
        ui.Window.MouseDown(p, MouseButton.Left);
        ui.Window.MouseUp(p, MouseButton.Left);
        ui.Pump();
    }

    [AvaloniaFact]
    public async Task Clicking_the_output_selector_opens_the_apps_own_list_and_picking_a_device_saves_it()
    {
        var (ui, output) = await SettingsOpen();
        Assert.Equal(ui.Vm.Settings.OutputDevices.Count, output.ItemCount);

        Click(ui, output);
        Assert.True(output.IsDropDownOpen);

        // The app's selector: its chevron key, and a list drawn in the window itself rather than a separate OS window.
        Assert.Contains(output.GetVisualDescendants(), v => v is StrokeIcon { Name: "Chevron" });
        var popup = output.GetVisualDescendants().OfType<Popup>().Single();
        Assert.True(popup.ShouldUseOverlayLayer);
        var rows = popup.Child!.GetVisualDescendants().OfType<ComboBoxItem>().ToList();
        Assert.Equal(ui.Vm.Settings.OutputDevices.Count, rows.Count);
        Assert.Same(ui.Window, TopLevel.GetTopLevel(rows[0]));
        Assert.All(rows, r => Assert.True(r.Bounds.Height >= 40, "rows are big enough to hit from a few feet away"));

        var pick = ui.Vm.Settings.OutputDevices.First(d => d != ui.Vm.Settings.OutputDevice);
        Click(ui, rows.Single(r => Equals(r.Content, pick)));
        Assert.False(output.IsDropDownOpen);
        Assert.Equal(pick, ui.Vm.Settings.OutputDevice);
        Assert.Contains(UiCommandNames.SettingsSet, ui.Mock.Log);
        Assert.True(ui.Vm.Settings.IsOpen);
    }

    [AvaloniaFact]
    public async Task With_a_list_open_Escape_closes_the_list_and_not_the_sheet_and_digits_leave_the_mixer_alone()
    {
        var ui = new UiHarness();
        await ui.Vm.OpenPath("/music/Song.mp3");
        ui.Advance(3);
        await ui.Vm.Settings.OpenAt(SettingsPane.Audio);
        ui.Settle(0.3);
        var output = ui.Find<SettingsSheet>("SettingsSheet").GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "OutputCombo");
        output.BringIntoView();
        ui.Settle(0.1);
        Click(ui, output);
        Assert.True(output.IsDropDownOpen);

        ui.Window.KeyPress(Key.D2, RawInputModifiers.None, PhysicalKey.Digit2, "2");
        Assert.False(ui.Mock.Current.Stems[1].Mute);

        ui.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        ui.Pump();
        Assert.False(output.IsDropDownOpen);
        Assert.True(ui.Vm.Settings.IsOpen);               // the sheet is still there

        ui.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        ui.Pump();
        Assert.False(ui.Vm.Settings.IsOpen);              // a second Esc closes it
    }

    [AvaloniaFact]
    public async Task The_input_strips_selector_opens_and_picks_a_device_too()
    {
        var ui = new UiHarness();
        await ui.Vm.InitializeAsync();
        await ui.Vm.OpenPath("/music/Song.mp3");
        ui.Advance(3);
        var combo = ui.Find<InputStripView>("InputStrip").GetVisualDescendants().OfType<ComboBox>().Single();
        Click(ui, combo);
        Assert.True(combo.IsDropDownOpen);
        var rows = combo.GetVisualDescendants().OfType<Popup>().Single().Child!.GetVisualDescendants().OfType<ComboBoxItem>().ToList();
        Assert.Equal(ui.Vm.Input.Devices.Count, rows.Count);
        var pick = ui.Vm.Input.Devices.Last();
        Click(ui, rows.Last());
        Assert.Equal(pick, ui.Vm.Input.Device);
    }

    [AvaloniaFact]
    public void A_drop_that_cannot_be_read_shows_a_sentence_and_the_window_carries_on()
    {
        var ui = new UiHarness();
        var reported = new List<(string What, Exception Ex)>();
        ui.Window.ReportFailure = (what, ex) => reported.Add((what, ex));

        // An item that fails when read, as a file promise from another app can.
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(DataFormat.File, () => throw new IOException("the promised file is not there yet")));
        var center = new Point(ui.Window.Width / 2, ui.Window.Height / 2);
        ui.Window.DragDrop(center, RawDragEventType.DragEnter, data, DragDropEffects.Copy, RawInputModifiers.None);
        ui.Window.DragDrop(center, RawDragEventType.Drop, data, DragDropEffects.Copy, RawInputModifiers.None);
        ui.Pump();

        Assert.True(ui.Vm.HasAlert);
        Assert.Contains("could not be opened", ui.Vm.AlertText);
        Assert.Single(reported);
        Assert.False(ui.Vm.IsDragOver);
        Assert.True(ui.Vm.IsEmptyView);                    // still usable: nothing half-opened
    }

    [AvaloniaFact]
    public async Task After_a_bad_drop_a_good_one_opens()
    {
        var ui = new UiHarness();
        ui.Window.ReportFailure = (_, _) => { };
        var bad = new DataTransfer();
        bad.Add(DataTransferItem.Create(DataFormat.File, () => throw new IOException("not readable")));
        var center = new Point(ui.Window.Width / 2, ui.Window.Height / 2);
        ui.Window.DragDrop(center, RawDragEventType.DragEnter, bad, DragDropEffects.Copy, RawInputModifiers.None);
        ui.Window.DragDrop(center, RawDragEventType.Drop, bad, DragDropEffects.Copy, RawInputModifiers.None);
        ui.Pump();
        Assert.True(ui.Vm.HasAlert);

        var dir = Directory.CreateTempSubdirectory("stem-drop").FullName;
        var path = Path.Combine(dir, "Second Song.wav");
        await File.WriteAllBytesAsync(path, []);
        var good = new DataTransfer();
        good.Add(DataTransferItem.CreateFile(await ui.Window.StorageProvider.TryGetFileFromPathAsync(path)));
        ui.Window.DragDrop(center, RawDragEventType.DragEnter, good, DragDropEffects.Copy, RawInputModifiers.None);
        ui.Window.DragDrop(center, RawDragEventType.Drop, good, DragDropEffects.Copy, RawInputModifiers.None);
        ui.Pump();
        Assert.Equal("Second Song", ui.Mock.Current.Track?.Title);
        Assert.False(ui.Vm.HasAlert);
    }
}
