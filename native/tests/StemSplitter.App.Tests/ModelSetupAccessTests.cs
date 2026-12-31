#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using StemSplitter.App.Views;
using StemSplitter.ViewModels.Mock;

namespace StemSplitter.App.Tests;

/// <summary>The model's setup by keyboard and for a screen reader: where the focus goes, what has a name, what is announced.</summary>
public class ModelSetupAccessTests
{
    private static Control? Focused(UiHarness ui) => ui.Window.FocusManager?.GetFocusedElement() as Control;

    private static void Press(UiHarness ui, PhysicalKey key)
    {
        ui.Window.KeyPressQwerty(key, RawInputModifiers.None);
        ui.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        ui.Pump();
    }

    /// <summary>Tabs until <paramref name="name"/> has the focus.</summary>
    private static void TabTo(UiHarness ui, string name)
    {
        for (int i = 0; i < 40 && Focused(ui)?.Name != name; i++) Press(ui, PhysicalKey.Tab);
        Assert.Equal(name, Focused(ui)?.Name);
    }

    private static void EveryButtonHasAName(UiHarness ui)
    {
        foreach (var button in ui.Find<ModelSetupView>("ModelSetup").GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible))
            Assert.False(string.IsNullOrWhiteSpace(ControlAutomationPeer.CreatePeerForElement(button).GetName()), $"{button.Name ?? "a button"} has no spoken name");
    }

    [AvaloniaFact]
    public async Task From_a_song_with_no_model_to_a_ready_model_by_keyboard()
    {
        var ui = new UiHarness(scenario: new MockScenario { ModelMissing = true, ModelSetupHoldAt = 0.48 });
        await ui.Vm.OpenPath("/m/Song.mp3");
        ui.Pump();
        Assert.True(ui.Vm.Settings.IsOpen);
        Assert.Equal("ConsentHeading", Focused(ui)?.Name);
        Assert.Contains("scientific purposes", AutomationProperties.GetHelpText(Focused(ui)!));
        EveryButtonHasAName(ui);

        TabTo(ui, "DeclineModel");
        TabTo(ui, "AcceptModel");
        Press(ui, PhysicalKey.Enter);
        Assert.Equal("WorkingHeading", Focused(ui)?.Name);
        Assert.False(string.IsNullOrEmpty(ControlAutomationPeer.CreatePeerForElement(ui.Find<ProgressBar>("ModelBar")).GetName()));
        EveryButtonHasAName(ui);

        TabTo(ui, "CancelModel");
        Press(ui, PhysicalKey.Enter);
        ui.Settle(0.1);
        Assert.Contains("heading", Focused(ui)!.Classes);
        ui.Mock.Scenario.ModelSetupHoldAt = null;
        TabTo(ui, "ResumeModel");
        Press(ui, PhysicalKey.Enter);
        ui.Settle(0.1);
        Assert.True(ui.Find<Control>("ModelReady").IsVisible);
        Assert.Contains("heading", Focused(ui)!.Classes);
        EveryButtonHasAName(ui);

        var spoken = ui.Find<TextBlock>("SetupSpoken");
        Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(spoken));
        Assert.Contains("htdemucs", spoken.Text);
    }

    [AvaloniaFact]
    public async Task A_failure_takes_the_focus_and_can_be_tried_again_by_keyboard()
    {
        var ui = new UiHarness(scenario: new MockScenario { ModelMissing = true, ModelSetupFailure = "network" });
        await ui.Vm.OpenPath("/m/Song.mp3");
        ui.Pump();
        TabTo(ui, "AcceptModel");
        Press(ui, PhysicalKey.Enter);
        ui.Settle(0.1);
        Assert.Equal("ModelErrorTitle", Focused(ui)?.Name);
        EveryButtonHasAName(ui);
        TabTo(ui, "RetryModel");
    }

    [AvaloniaFact]
    public async Task Tab_stays_in_the_sheet_and_closing_gives_the_focus_back()
    {
        var ui = new UiHarness(scenario: new MockScenario());
        var before = ui.Window.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && b.IsEffectivelyEnabled && b.Focusable);
        before.Focus(NavigationMethod.Tab);
        await ui.Vm.Settings.Open();
        ui.Pump();
        Assert.Equal("PaneHeading", Focused(ui)?.Name);
        var sheet = ui.Window.GetVisualDescendants().OfType<SettingsSheet>().Single();
        for (int i = 0; i < 40; i++)
        {
            Press(ui, PhysicalKey.Tab);
            Assert.True(Focused(ui) is { } f && sheet.IsVisualAncestorOf(f), $"Tab {i + 1} left the sheet for {Focused(ui)?.Name}");
        }
        await ui.Vm.Settings.Close();
        ui.Pump();
        Assert.Same(before, Focused(ui));
    }

    [AvaloniaFact]
    public void The_alert_bar_is_announced() =>
        Assert.Equal(AutomationLiveSetting.Assertive, AutomationProperties.GetLiveSetting(new UiHarness().Find<Control>("AlertText")));
}
