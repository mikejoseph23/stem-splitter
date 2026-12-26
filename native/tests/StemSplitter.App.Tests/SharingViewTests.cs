#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using StemSplitter.App.Views;
using StemSplitter.Core.Localization;
using StemSplitter.ViewModels;
using StemSplitter.ViewModels.Commands;
using StemSplitter.ViewModels.Mock;

namespace StemSplitter.App.Tests;

/// <summary>"Share songs with Play Music Online" in Settings on screen. Images go to <c>STEM_GALLERY_DIR</c> when it is set.</summary>
public class SharingViewTests
{
    private const long Size = 13_314_398_618;
    private static readonly string Shared = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Music", "Shared Song Library");
    private static readonly SharingInfo Off = new("off", Shared, 34, Size), On = new("on", Shared);

    private static async Task<UiHarness> Open(SharingInfo sharing, bool firstRun = false)
    {
        var ui = new UiHarness(scenario: new MockScenario { Sharing = sharing, FirstRun = firstRun });
        await ui.Vm.InitializeAsync();
        if (!firstRun) await ui.Vm.Settings.OpenAt(SettingsPane.ModelAndSongs);
        else ui.Vm.Settings.ShowPaneCommand.Execute(SettingsPane.ModelAndSongs);
        ui.Pump();
        return ui;
    }

    private static object? Focused(UiHarness ui) => (ui.Window.FocusManager?.GetFocusedElement() as Control)?.Name;

    private static void Press(UiHarness ui, PhysicalKey key)
    {
        ui.Window.KeyPressQwerty(key, RawInputModifiers.None);
        ui.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        ui.Pump();
    }

    [AvaloniaFact]
    public async Task The_question_has_Cancel_focused_Esc_takes_it_back_and_Return_never_shares()
    {
        var ui = await Open(Off);
        ui.Find<Button>("SharingTurnOn").Focus(NavigationMethod.Tab);
        Press(ui, PhysicalKey.Enter);
        Assert.True(ui.Find<Border>("SharingQuestion").IsEffectivelyVisible);
        Assert.Equal("SharingCancel", Focused(ui));
        Press(ui, PhysicalKey.Escape);
        Assert.False(ui.Vm.Settings.Sharing.IsAsking);
        Assert.True(ui.Vm.Settings.IsOpen);
        Assert.Equal("SharingTurnOn", Focused(ui));

        Press(ui, PhysicalKey.Enter);
        Press(ui, PhysicalKey.Enter); // on Cancel
        Assert.Equal((false, "off", "SharingTurnOn"), (ui.Vm.Settings.Sharing.IsAsking, ui.Mock.Scenario.Sharing.Status, Focused(ui)));

        Press(ui, PhysicalKey.Enter);
        var yes = ui.Find<Button>("SharingConfirm");
        yes.Focus(NavigationMethod.Tab);
        Press(ui, PhysicalKey.Enter);
        Assert.Equal("on", ui.Mock.Scenario.Sharing.Status);
        Assert.False(ui.Find<Button>("SharingTurnOn").IsEffectivelyVisible);
        Assert.Equal("Share songs with Play Music Online, On", AutomationProperties.GetName(ui.Find<TextBlock>("SharingOn")));
    }

    [AvaloniaFact]
    public async Task Linux_and_the_first_run_sheet_do_not_show_it()
    {
        Assert.False((await Open(Off with { Status = "unsupported" })).Find<StackPanel>("SharingGroup").IsVisible);
        Assert.False((await Open(Off, firstRun: true)).Find<StackPanel>("SharingGroup").IsVisible);
        Assert.True((await Open(Off)).Find<StackPanel>("SharingGroup").IsVisible);
    }

    [AvaloniaFact]
    public async Task A_removed_app_says_so_and_the_focus_goes_on()
    {
        var ui = new UiHarness(scenario: new MockScenario { Sharing = On });
        ui.Mock.Scenario.AllowedApps.Add(new AllowedAppInfo("pmo", "Play Music Online", UiHarness.Now));
        await ui.Vm.InitializeAsync();
        await ui.Vm.Settings.OpenAt(SettingsPane.General);
        ui.Pump();
        var remove = ui.Find<Button>("RemoveApp");
        remove.Focus(NavigationMethod.Tab);
        Press(ui, PhysicalKey.Enter);
        Assert.False(remove.IsEffectivelyVisible);
        Assert.Equal("SettingsGuideLink", Focused(ui));
        Assert.Contains("it can still use your shared songs", ui.Vm.Settings.AllowedApps[0].StatusText);
        Keep(ui, "removed", "en");
    }

    [AvaloniaTheory]
    [MemberData(nameof(PracticeFitTests.Languages), MemberType = typeof(PracticeFitTests))]
    public async Task Every_state_fits_its_words(string lang)
    {
        var before = CultureInfo.CurrentUICulture;
        var numbers = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(lang);
            foreach (var (state, info, ask) in new[]
            {
                ("off", Off, false), ("question", Off, true), ("on", On, false),
                ("waiting", new SharingInfo("turned_on", Shared, Restarts: true), false), ("by-hand", new SharingInfo("turned_on", Shared), false),
                ("moving", On with { MoveTotal = 34, MoveDone = 12, Moving = true }, false), ("in-use", On with { MoveTotal = 34, MoveDone = 33, Waiting = 1 }, false),
                ("folder", new SharingInfo("folder_named", "/tmp/try-out/library"), false),
            })
            {
                var ui = await Open(info);
                if (ask) await ui.Vm.Settings.Sharing.TurnOnCommand.ExecuteAsync(null);
                Fits(ui, lang, state);
            }
            foreach (var (state, problem) in new[]
            {
                ("no-space", CoreText.Format("Sharing.NoSpace", 3.2)), ("newer", CoreText.Get("Sharing.Newer")), ("no-access", CoreText.Get("Sharing.NoAccess")),
            })
            {
                var ui = await Open(Off);
                ui.Mock.Scenario.SharingProblem = problem;
                await ui.Vm.Settings.Sharing.TurnOnCommand.ExecuteAsync(null);
                if (lang == "de") Assert.NotEqual(problem, ui.Vm.Settings.Sharing.Notice); // translated from the core's English
                if (lang == "de" && state == "no-space") Assert.Contains("3,2 GB", ui.Vm.Settings.Sharing.Notice);
                Fits(ui, lang, state);
            }
        }
        finally { (CultureInfo.CurrentUICulture, CultureInfo.CurrentCulture) = (before, numbers); }
    }

    private static void Fits(UiHarness ui, string lang, string state)
    {
        ui.Pump();
        var group = ui.Find<StackPanel>("SharingGroup");
        Assert.True(group.IsEffectivelyVisible);
        foreach (var text in group.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text) && t.Name != "SharingSpoken"))
        {
            var right = text.TranslatePoint(new Point(text.Bounds.Width, 0), group)!.Value.X;
            Assert.True(right <= group.Bounds.Width + 0.5, $"{lang} {state}: '{text.Text}' runs out of the sheet");
            if (text.TextWrapping != TextWrapping.Wrap) Assert.True(text.Bounds.Width + 0.5 >= text.DesiredSize.Width - text.Margin.Left - text.Margin.Right, $"{lang} {state}: '{text.Text}' is cut");
        }
        Assert.True(ui.Find<TextBlock>("SharingBody").Bounds.Width is 0 or > 180, $"{lang} {state}: no room for the sentences");
        Keep(ui, state, lang);
    }

    private static void Keep(UiHarness ui, string state, string lang)
    {
        if (Environment.GetEnvironmentVariable("STEM_GALLERY_DIR") is { Length: > 0 } dir && lang is "en" or "de")
            ui.Save(Path.Combine(dir!, $"setting-{state}-{lang}.png"));
    }
}
