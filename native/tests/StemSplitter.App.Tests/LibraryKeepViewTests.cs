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

    private const string Album = "e4d3c2b1a0f9e8d7-htdemucs";

    /// <summary>The drawer with 24.7 GB of kept songs: two songs, one with the person's own work, and a live session.</summary>
    private static async Task<(UiHarness Ui, LibraryDrawer Drawer)> FullDrawer()
    {
        var (ui, drawer) = await Drawer();
        ui.Mock.EditSong(Kept, t => t with { Title = "Marcus Bell - Radio Hour", Bytes = 28L << 27, Duration = 4190 });
        ui.Mock.EditSong(Album, t => t with { Title = "Hana Ode - Garden Session", Kept = true, Bytes = 724L << 20, Duration = 1045 });
        ui.Mock.EditSong(Worked, t => t with { Title = "The Lantern Room - Mill Street Concert", Kept = true, Bytes = 12L << 30, Duration = 5790 });
        ui.Mock.EditSong(Live, t => t with { Title = "Live: Winter Concert, Both Sets", Shared = false, OwnWork = false, Bytes = 17L << 29, Duration = 8460 });
        await ui.Vm.Library.Refresh();
        ui.Settle(0.1);
        return (ui, drawer);
    }

    private static string[] Rows(LibraryDrawer drawer) => drawer.GetVisualDescendants().OfType<Border>()
        .Where(b => b.Classes.Contains("libitem")).OrderBy(b => b.TranslatePoint(default, drawer)!.Value.Y)
        .Select(b => ((ViewModels.LibraryItemViewModel)b.DataContext!).Track.Id).ToArray();

    [AvaloniaFact]
    public async Task The_review_works_from_the_keyboard_and_the_focus_stays_where_it_helps()
    {
        var (ui, drawer) = await FullDrawer();
        var link = ui.Find<Button>("ReviewLink");
        object? Focused() => ui.Window.FocusManager!.GetFocusedElement();
        Assert.True(link.IsEffectivelyVisible);
        Assert.Equal("Review songs", Avalonia.Automation.AutomationProperties.GetName(link));
        Assert.Equal("Shows your kept songs, largest first.", Avalonia.Automation.AutomationProperties.GetHelpText(link));
        Assert.False(In<TextBlock>(Row(drawer, Kept), "SongSize").IsVisible);

        link.Focus(NavigationMethod.Tab);
        Press(ui, PhysicalKey.Enter);
        Assert.Equal([Worked, Live, Kept, Album], Rows(drawer));
        Assert.Same(link, Focused());
        Assert.Contains(":focus-visible", link.Classes);
        Assert.Equal("Show all songs", Avalonia.Automation.AutomationProperties.GetName(link));
        Assert.True(ui.Find<TextBlock>("ReviewHint").IsEffectivelyVisible);
        Assert.True(In<TextBlock>(Row(drawer, Live), "ReviewMark").IsVisible);
        Assert.Equal("8.5 GB, live session, only copy.", Avalonia.Automation.AutomationProperties.GetHelpText(Song(Row(drawer, Live))));

        // Stop keeping from the row's menu: the focus stays on the song.
        if (OperatingSystem.IsMacOS())
        {
            var row = Row(drawer, Worked);
            Song(row).Focus(NavigationMethod.Tab);
            Press(ui, PhysicalKey.Enter, RawInputModifiers.Control);
            Press(ui, PhysicalKey.ArrowDown);
            Press(ui, PhysicalKey.Enter);
            Assert.Same(Song(row), Focused());
        }
        else await ui.Vm.Library.Rows[0].KeepCommand.ExecuteAsync(null);
        ui.Settle(0.1);
        Assert.Equal("Not kept, but has your own work", In<TextBlock>(Row(drawer, Worked), "ReviewMark").Text);
        Assert.Equal([Worked, Live, Kept, Album], Rows(drawer));

        // Delete with the keyboard: Esc takes back the question only; afterwards the song in its place has the focus.
        ui.Vm.Library.Rows[2].AskDeleteCommand.Execute(null);
        ui.Settle(0.1);
        Press(ui, PhysicalKey.Escape);
        Assert.True(ui.Vm.Library.IsReviewing);
        ui.Vm.Library.Rows[2].AskDeleteCommand.Execute(null);
        ui.Settle(0.1);
        In<Button>(Row(drawer, Kept), "DeleteConfirm").Focus(NavigationMethod.Tab);
        Press(ui, PhysicalKey.Enter);
        Assert.Equal([Worked, Live, Album], Rows(drawer));
        Assert.Same(Song(Row(drawer, Album)), Focused());

        // Back: the kept songs are under the limit now, so the link is gone and the first song has the focus.
        link.Focus(NavigationMethod.Tab);
        Press(ui, PhysicalKey.Enter);
        Assert.False(link.IsVisible);
        Assert.Same(Song(Row(drawer, Rows(drawer)[0])), Focused());
        Press(ui, PhysicalKey.Escape);
        Assert.False(ui.Vm.Library.IsOpen);
    }

    [AvaloniaTheory]
    [MemberData(nameof(PracticeFitTests.Languages), MemberType = typeof(PracticeFitTests))]
    public async Task The_review_fits_in_every_language(string lang)
    {
        var before = CultureInfo.CurrentUICulture;
        var formats = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(lang);
            if (lang != "qps-ploc") CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(lang);
            var (ui, drawer) = await FullDrawer();
            var line = ui.Find<TextBlock>("LibraryHeading");
            var link = ui.Find<Button>("ReviewLink");
            void OneLine()
            {
                // The link follows on the same line in the languages people read.
                if (lang is "en" or "de") Assert.Equal(line.TranslatePoint(new Point(0, line.Bounds.Height / 2), drawer)!.Value.Y, ui.CenterOf(link).Y, 2.0);
            }
            Whole(drawer, lang);
            OneLine();
            Shot(ui, $"line-{lang}");
            link.Focus(NavigationMethod.Tab);
            Shot(ui, $"line-focus-{lang}");
            Press(ui, PhysicalKey.Enter);
            Whole(drawer, lang);
            OneLine();
            Shot(ui, $"review-{lang}");
            foreach (var item in ui.Vm.Library.Rows.Where(i => i.Track.Id is Kept or Worked).ToList()) await item.KeepCommand.ExecuteAsync(null);
            ui.Settle(0.1);
            Whole(drawer, lang);
            Shot(ui, $"stopped-{lang}");
            ui.Vm.Library.Rows.Single(i => i.Track.Id == Live).AskDeleteCommand.Execute(null);
            ui.Settle(0.15);
            Whole(drawer, lang);
            Shot(ui, $"live-delete-{lang}");
        }
        finally { CultureInfo.CurrentUICulture = before; CultureInfo.CurrentCulture = formats; }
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
            Whole(group, lang); // the row stays and says what that means
            await ui.Vm.Settings.Close();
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
