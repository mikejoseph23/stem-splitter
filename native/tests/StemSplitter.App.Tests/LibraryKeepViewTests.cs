#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using StemSplitter.App.Views;
using StemSplitter.ViewModels.Commands;
using StemSplitter.ViewModels.Mock;

namespace StemSplitter.App.Tests;

/// <summary>Keep, the space line and the delete question in the library drawer, and the allowed apps in Settings, in every language. Images go to <c>STEM_GALLERY_DIR</c> when it is set.</summary>
public class LibraryKeepViewTests
{
    private const string Kept = "9b2e7c11a0d4f388-htdemucs", Shared = "3fa1c2d4e5b60718-htdemucs", Worked = "70b5aa9e2c3d4e1f-htdemucs", Live = "live5c0a77e2b913-htdemucs";

    private static async Task<(UiHarness Ui, LibraryDrawer Drawer)> Drawer()
    {
        var ui = new UiHarness();
        ui.Mock.EditSong(Kept, t => t with { Title = "The Lantern Room - Harbor Lights", Kept = true });
        ui.Mock.EditSong(Shared, t => t with { Title = "Marcus Bell - Copper Sky", Shared = true });
        ui.Mock.EditSong(Worked, t => t with { Title = "Marcus Bell - Slow Train Home", Shared = true, OwnWork = true });
        ui.Mock.EditSong(Live, t => t with { Title = "Live: Rehearsal", Kept = true, Shared = true, OwnWork = true });
        ui.Mock.EditSong("1c0ffee2d3e4f5a6-htdemucs", t => t with { Title = "Hana Ode - Paper Boats" });
        await ui.Vm.InitializeAsync();
        await ui.Vm.Library.Toggle();
        ui.Settle();
        return (ui, ui.Find<LibraryDrawer>("LibraryDrawer"));
    }

    private static Border Row(LibraryDrawer drawer, string id) => drawer.GetVisualDescendants().OfType<Border>()
        .Single(b => b.Classes.Contains("libitem") && b.DataContext is ViewModels.LibraryItemViewModel m && m.Track.Id == id);

    private static T In<T>(Visual row, string name) where T : Control => row.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static Button Song(Border row) => row.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("row"));

    private static void Press(UiHarness ui, PhysicalKey key, RawInputModifiers with = RawInputModifiers.None)
    {
        ui.Window.KeyPressQwerty(key, with);
        ui.Window.KeyReleaseQwerty(key, with);
        ui.Settle(0.1);
    }

    private static void Shot(UiHarness ui, string name)
    {
        if (Environment.GetEnvironmentVariable("STEM_GALLERY_DIR") is { Length: > 0 } dir) ui.Save(Path.Combine(dir, name + ".png"));
    }

    [AvaloniaFact]
    public async Task The_menu_keeps_a_song_and_a_live_session_has_no_such_item()
    {
        var (ui, drawer) = await Drawer();
        Assert.True(In<StackPanel>(Row(drawer, Kept), "KeptMark").IsVisible);
        Assert.False(In<StackPanel>(Row(drawer, Live), "KeptMark").IsVisible);
        var row = Row(drawer, Shared);
        Assert.False(In<StackPanel>(row, "KeptMark").IsVisible);
        row.ContextMenu!.Open(row);
        ui.Settle(0.2);
        var keep = row.ContextMenu.Items.OfType<MenuItem>().First();
        Assert.False(keep.IsChecked);
        Assert.Equal("A kept song is never removed to make room.", ToolTip.GetTip(keep));
        keep.Command!.Execute(null);
        ui.Settle(0.2);
        Assert.True(keep.IsChecked);
        Assert.True(In<StackPanel>(row, "KeptMark").IsVisible);
        row.ContextMenu.Close();

        var live = Row(drawer, Live);
        live.ContextMenu!.Open(live);
        ui.Settle(0.2);
        Assert.False(live.ContextMenu.Items.OfType<MenuItem>().First().IsVisible);
        live.ContextMenu.Close();
    }

    [AvaloniaTheory]
    [InlineData(PhysicalKey.Enter, RawInputModifiers.Control)]
    [InlineData(PhysicalKey.F10, RawInputModifiers.Shift)]
    public async Task The_menu_opens_from_the_keyboard_and_Esc_closes_only_the_menu(PhysicalKey key, RawInputModifiers with)
    {
        if (key == PhysicalKey.Enter && !OperatingSystem.IsMacOS()) return; // the Mac's own key
        var (ui, drawer) = await Drawer();
        var row = Row(drawer, Shared);
        Song(row).Focus(NavigationMethod.Tab);
        Press(ui, key, with);
        Assert.True(row.ContextMenu!.IsOpen);
        Press(ui, PhysicalKey.ArrowDown);
        Press(ui, PhysicalKey.Enter);
        Assert.True(ui.Vm.Library.Items.Single(i => i.Track.Id == Shared).IsKept); // the first item is Keep
        Press(ui, key, with);
        Assert.True(row.ContextMenu.IsOpen);
        Press(ui, PhysicalKey.Escape);
        Assert.False(row.ContextMenu.IsOpen);
        Assert.True(ui.Vm.Library.IsOpen);
    }

    [AvaloniaFact]
    public async Task The_delete_question_has_the_focus_on_Cancel_and_Esc_takes_only_it_back()
    {
        var (ui, drawer) = await Drawer();
        var row = Row(drawer, Shared);
        var item = ui.Vm.Library.Items.Single(i => i.Track.Id == Shared);
        item.AskDeleteCommand.Execute(null);
        ui.Settle(0.1);
        Assert.Same(In<Button>(row, "DeleteCancel"), ui.Window.FocusManager!.GetFocusedElement());
        Press(ui, PhysicalKey.Enter);
        Assert.False(item.IsConfirmingDelete);
        Assert.Same(Song(row), ui.Window.FocusManager.GetFocusedElement());
        item.AskDeleteCommand.Execute(null);
        ui.Settle(0.1);
        Press(ui, PhysicalKey.Escape);
        Assert.False(item.IsConfirmingDelete);
        Assert.True(ui.Vm.Library.IsOpen);
        Assert.Contains(item, ui.Vm.Library.Items);

        // Asking about a song further up while a question is open: the focus is on the new question's Cancel.
        ui.Vm.Library.Items.Single(i => i.Track.Id == Worked).AskDeleteCommand.Execute(null);
        ui.Settle(0.1);
        item.AskDeleteCommand.Execute(null);
        ui.Settle(0.1);
        Assert.Same(In<Button>(row, "DeleteCancel"), ui.Window.FocusManager.GetFocusedElement());
    }

    [AvaloniaTheory]
    [MemberData(nameof(PracticeFitTests.Languages), MemberType = typeof(PracticeFitTests))]
    public async Task The_words_fit_in_every_language(string lang)
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(lang);
            var (ui, drawer) = await Drawer();
            Shot(ui, $"drawer-{lang}");
            Whole(drawer, lang);
            foreach (string id in new[] { Kept, Live })
            {
                var row = Row(drawer, id);
                row.ContextMenu!.Open(row);
                ui.Settle(0.3);
                if (Environment.GetEnvironmentVariable("STEM_GALLERY_DIR") is { Length: > 0 } dir)
                {
                    using var frame = TopLevel.GetTopLevel(row.ContextMenu)!.CaptureRenderedFrame()!; // the menu is a window of its own
                    Directory.CreateDirectory(dir);
                    frame.Save(Path.Combine(dir, $"menu-{lang}-{id[..4]}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                }
                row.ContextMenu.Close();
                ui.Settle(0.1);
            }
            foreach (string id in new[] { Shared, Worked, Live, "e4d3c2b1a0f9e8d7-htdemucs" })
            {
                ui.Vm.Library.Items.Single(i => i.Track.Id == id).AskDeleteCommand.Execute(null);
                ui.Settle(0.15);
                Whole(drawer, lang);
                Shot(ui, $"delete-{lang}-{id[..4]}");
            }
            ui.Vm.Library.CancelDelete();
            ui.Vm.Library.Close();

            ui.Mock.Scenario.AllowedApps.Add(new AllowedAppInfo("x", "Play Music Online", UiHarness.Now));
            await ui.Vm.Settings.Open();
            ui.Settle();
            var group = ui.Find<StackPanel>("AppsGroup");
            Assert.True(group.IsEffectivelyVisible);
            group.BringIntoView();
            ui.Pump();
            Whole(group, lang);
            Shot(ui, $"settings-{lang}");
            await ui.Vm.Settings.AllowedApps[0].RemoveCommand.ExecuteAsync(null);
            ui.Pump();
            Assert.False(group.IsVisible);
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    /// <summary>No text on one line is cut, and nothing runs out at the side.</summary>
    private static void Whole(Control area, string lang)
    {
        foreach (var text in area.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text) && t.TextTrimming == TextTrimming.None))
        {
            double right = text.TranslatePoint(new Point(text.Bounds.Width, 0), area)!.Value.X;
            Assert.True(right <= area.Bounds.Width + 0.5, $"{lang}: '{text.Text}' runs out");
            if (text.TextWrapping != TextWrapping.NoWrap) continue;
            var free = new TextBlock { Text = text.Text, FontSize = text.FontSize, FontFamily = text.FontFamily, FontWeight = text.FontWeight, LetterSpacing = text.LetterSpacing };
            free.Measure(Size.Infinity);
            Assert.True(text.Bounds.Width + 1 >= free.DesiredSize.Width, $"{lang}: '{text.Text}' is cut");
        }
    }
}
