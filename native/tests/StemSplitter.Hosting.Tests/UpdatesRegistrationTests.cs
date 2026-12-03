using Microsoft.Extensions.DependencyInjection;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Updates;
using StemSplitter.Hosting;
using StemSplitter.Platform.Linux.Updates;
using StemSplitter.Platform.Mac.Updates;

namespace StemSplitter.Hosting.Tests;

/// <summary>Who gets which updater: the app gets the platform's, every other head and every test host gets NoUpdates.</summary>
public class UpdatesRegistrationTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("stem-updates").FullName;

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    private HostOptions Real(PlatformKind os, bool app) =>
        HostOptions.ForTests(_temp) with { UseFakes = false, Platform = os, AppUpdates = app };

    [Fact]
    public async Task The_cli_mcp_and_headless_host_say_updates_come_through_the_app()
    {
        await using var host = StemSplitterHost.Create(Real(PlatformKind.MacOS, app: false));
        var updates = Assert.IsType<NoUpdates>(host.Get<IUpdateService>());
        Assert.Equal("Updates come through the app.", updates.Availability.Reason);
        Assert.Empty(host.Services.GetServices<IStartsWithUi>());
        Assert.False(HostOptions.Production.AppUpdates);
        Assert.True(HostOptions.App.AppUpdates);
    }

    [Fact]
    public async Task A_test_host_never_gets_a_real_updater_even_for_the_app()
    {
        await using var host = StemSplitterHost.Create(HostOptions.ForTests(_temp) with { AppUpdates = true });
        Assert.IsType<NoUpdates>(host.Get<IUpdateService>());
    }

    [Fact]
    public async Task The_mac_app_gets_sparkle_behind_both_the_seam_and_the_ui_start()
    {
        await using var host = StemSplitterHost.Create(Real(PlatformKind.MacOS, app: true));
        var updates = Assert.IsType<MacSparkleUpdates>(host.Get<IUpdateService>());
        Assert.Same(updates, Assert.Single(host.Services.GetServices<IStartsWithUi>()));
        // The test host is not inside an app bundle, so there is no feed, as in a dev build; nothing is loaded or started.
        // Sparkle exists on a Mac only: another OS building this registration (the Windows lane) is told so first.
        Assert.Equal(OperatingSystem.IsMacOS() ? MacSparkleUpdates.NoFeedReason : "Updates through Sparkle need macOS.", updates.Availability.Reason);
    }

    [Fact]
    public async Task The_windows_app_gets_the_feed_updater_behind_both_faces_and_a_dev_build_has_no_feed()
    {
        await using var host = StemSplitterHost.Create(Real(PlatformKind.Windows, app: true));
        var updates = Assert.IsType<FeedUpdates>(host.Get<IUpdateService>());
        Assert.Same(updates, Assert.Single(host.Services.GetServices<IStartsWithUi>()));
        // The test host has no update.json beside it, as in a dev build: nothing is fetched or scheduled.
        Assert.Equal(FeedUpdates.NoFeedReason, updates.Availability.Reason);
        Assert.False(updates.CanCheckInteractively);
    }

    [Fact]
    public async Task The_linux_app_gets_the_feed_updater_with_the_appimage_installer_and_the_desktop_entry()
    {
        await using var host = StemSplitterHost.Create(Real(PlatformKind.Linux, app: true));
        var updates = Assert.IsType<FeedUpdates>(host.Get<IUpdateService>());
        Assert.IsType<Ed25519Trust>(host.Get<IInstallerTrust>());
        Assert.IsType<AppImageInstaller>(host.Get<IInstallerLauncher>());
        var starts = host.Services.GetServices<IStartsWithUi>().ToList();
        Assert.Equal(2, starts.Count);
        Assert.Same(updates, starts[0]);
        Assert.IsType<AppImageDesktopEntry>(starts[1]);
        // The test host has no update.json beside it, as in a dev build: nothing is fetched or scheduled.
        Assert.Equal(FeedUpdates.NoFeedReason, updates.Availability.Reason);
        Assert.False(updates.CanCheckInteractively);
    }

    [Fact]
    public async Task The_ui_start_hook_starts_whatever_the_host_registered_and_is_harmless_without_any()
    {
        await using (var app = AppHost.Create(HostOptions.ForTests(_temp)))
            app.StartWithUi(); // nothing registered: nothing happens

        await using var mac = AppHost.Create(Real(PlatformKind.MacOS, app: true));
        mac.StartWithUi(); // no feed outside a bundle: Sparkle is not started and nothing throws
        Assert.False(mac.Host.Get<IUpdateService>().CanCheckInteractively);
    }
}
