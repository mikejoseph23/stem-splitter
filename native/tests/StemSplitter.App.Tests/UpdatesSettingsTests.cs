using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using StemSplitter.Core.Platform;

namespace StemSplitter.App.Tests;

/// <summary>
/// The Updates group in the Settings sheet, rendered on the headless platform. Images go to <c>STEM_GALLERY_DIR</c> when
/// it is set, as in <see cref="GalleryTests"/>.
/// </summary>
public class UpdatesSettingsTests
{
    private static async Task<UiHarness> OpenSettings(IUpdateService? updates)
    {
        var ui = new UiHarness(updates: updates);
        await ui.Vm.Settings.Open();
        ui.Advance(0.1);
        ui.Find<Control>("UpdatesGroup").FindAncestorOfType<ScrollViewer>()!.ScrollToEnd(); // the group is last in the sheet
        ui.Pump();
        return ui;
    }

    private static void Shot(UiHarness ui, string name)
    {
        if (Environment.GetEnvironmentVariable("STEM_GALLERY_DIR") is { Length: > 0 } dir) ui.Save(Path.Combine(dir, name + ".png"));
        else ui.Pump();
    }

    [AvaloniaFact]
    public async Task A_build_without_a_feed_shows_the_switch_off_and_disabled_with_the_reason()
    {
        var ui = await OpenSettings(new FakeUpdates { Availability = Capability.No("This build has no update feed.") });

        var toggle = ui.Find<ToggleSwitch>("AutoUpdateSwitch");
        Assert.False(toggle.IsEnabled);
        Assert.False(toggle.IsChecked);
        var reason = ui.Find<TextBlock>("UpdatesUnavailable");
        Assert.True(reason.IsVisible);
        Assert.Equal("This build has no update feed.", reason.Text);
        Assert.False(ui.Find<Control>("DownloadsWaitNote").IsVisible);
        Assert.False(ui.Find<Button>("CheckUpdatesButton").IsVisible);
        Shot(ui, "settings-updates-dev");
    }

    [AvaloniaFact]
    public async Task Turning_checks_off_with_silent_download_on_says_downloads_wait_for_checks()
    {
        var updates = new FakeUpdates { AutomaticDownloads = true };
        var ui = await OpenSettings(updates);
        var toggle = ui.Find<ToggleSwitch>("AutoUpdateSwitch");
        Assert.True(toggle.IsEnabled);
        Assert.True(toggle.IsChecked);
        Assert.False(ui.Find<TextBlock>("UpdatesUnavailable").IsVisible);
        Assert.False(ui.Find<Control>("DownloadsWaitNote").IsVisible);

        toggle.IsChecked = false;
        ui.Pump();

        Assert.False(updates.AutomaticChecks);
        Assert.True(ui.Find<Control>("DownloadsWaitNote").IsVisible);
        updates.Raise(new UpdateStatus(UpdateStatusKind.Downloaded, Version: "1.1.0"));
        ui.Pump();
        ui.Find<Control>("UpdatesGroup").FindAncestorOfType<ScrollViewer>()!.ScrollToEnd();
        ui.Pump();
        Assert.True(ui.Find<TextBlock>("UpdatesStatus").IsVisible);
        Shot(ui, "settings-updates-release");
    }

    [AvaloniaFact]
    public async Task Check_for_updates_now_starts_a_check_and_shows_the_result()
    {
        var updates = new FakeUpdates();
        var ui = await OpenSettings(updates);
        var button = ui.Find<Button>("CheckUpdatesButton");
        Assert.True(button.IsVisible);
        Assert.True(button.IsEffectivelyEnabled);
        Assert.Equal("Check for updates now", button.Content);

        button.Command!.Execute(null);
        updates.CanCheck = false;
        updates.Raise(new UpdateStatus(UpdateStatusKind.Found, Version: "1.1.1"));
        ui.Pump();
        Assert.Equal(1, updates.InteractiveChecks);
        Assert.False(button.IsEffectivelyEnabled); // one check at a time

        updates.Raise(new UpdateStatus(UpdateStatusKind.Downloaded, Version: "1.1.1"));
        updates.CanCheck = true;
        updates.Raise(new UpdateStatus(UpdateStatusKind.Finished));
        ui.Pump();
        Assert.True(button.IsEffectivelyEnabled);
        Assert.Equal("Version 1.1.1 has downloaded and installs when you quit Stem Splitter.", ui.Find<TextBlock>("UpdatesStatus").Text);
        ui.Find<Control>("UpdatesGroup").FindAncestorOfType<ScrollViewer>()!.ScrollToEnd();
        ui.Pump();
        Shot(ui, "settings-updates-check-now");
    }
}
