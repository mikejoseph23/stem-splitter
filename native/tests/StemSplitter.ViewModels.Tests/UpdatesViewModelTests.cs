using StemSplitter.Core.Platform;
using StemSplitter.ViewModels.Mock;

namespace StemSplitter.ViewModels.Tests;

/// <summary>"Check for Updates…" and the Updates group in Settings, over a <see cref="FakeUpdates"/>.</summary>
public class UpdatesViewModelTests
{
    private readonly List<string> _errors = [];

    private UpdatesViewModel Make(FakeUpdates updates) => new(updates, new ImmediateDispatcher(), _errors.Add);

    [Fact]
    public void A_build_without_updates_disables_the_menu_item_and_the_switch_and_gives_the_reason()
    {
        var updates = new FakeUpdates { Availability = Capability.No("This build has no update feed.") };
        var vm = Make(updates);

        Assert.False(vm.IsAvailable);
        Assert.False(vm.MenuEnabled);
        Assert.False(vm.CheckCommand.CanExecute(null));
        Assert.Equal("This build has no update feed.", vm.MenuToolTip);
        Assert.Equal("This build has no update feed.", vm.UnavailableReason);
        Assert.False(vm.AutomaticChecks);
        Assert.False(vm.DownloadsWaitForChecks);
    }

    [Fact]
    public void The_view_models_default_is_that_updates_come_through_the_app()
    {
        var mock = new MockSession();
        var vm = new MainWindowViewModel(mock, mock, new ImmediateDispatcher(), mock.Scenario);
        Assert.False(vm.Updates.IsAvailable);
        Assert.Equal(NoUpdates.AppOnlyReason, vm.Updates.MenuToolTip);
    }

    [Fact]
    public void An_available_updater_enables_the_menu_item_only_while_it_can_start_a_check()
    {
        var updates = new FakeUpdates();
        var vm = Make(updates);
        Assert.True(vm.MenuEnabled);
        Assert.Null(vm.MenuToolTip);

        var changed = 0;
        vm.CheckCommand.CanExecuteChanged += (_, _) => changed++;
        updates.CanCheck = false; // a check is running
        updates.Raise(new UpdateStatus(UpdateStatusKind.Found, Version: "1.1.0"));
        Assert.False(vm.MenuEnabled);
        Assert.False(vm.CheckCommand.CanExecute(null));
        Assert.True(changed > 0);

        updates.CanCheck = true;
        updates.Raise(new UpdateStatus(UpdateStatusKind.Finished));
        Assert.True(vm.CheckCommand.CanExecute(null));
    }

    [Fact]
    public void Choosing_the_menu_item_hands_the_check_to_the_platforms_updater()
    {
        var updates = new FakeUpdates();
        var vm = Make(updates);
        vm.CheckCommand.Execute(null);
        Assert.Equal(1, updates.InteractiveChecks);
        Assert.Empty(_errors);
    }

    [Fact]
    public void A_check_from_settings_says_it_is_checking_until_the_updater_answers()
    {
        var updates = new FakeUpdates();
        var vm = Make(updates);
        vm.CheckCommand.Execute(null);
        Assert.Equal("Checking for updates…", vm.StatusText);

        updates.Raise(new UpdateStatus(UpdateStatusKind.UpToDate));
        updates.Raise(new UpdateStatus(UpdateStatusKind.Finished));
        Assert.Equal("Stem Splitter is up to date.", vm.StatusText);
    }

    [Fact]
    public void A_cycle_that_ends_without_a_sentence_clears_checking()
    {
        var updates = new FakeUpdates();
        var vm = Make(updates);
        vm.CheckCommand.Execute(null);
        updates.Raise(new UpdateStatus(UpdateStatusKind.Finished)); // Sparkle's window closed with nothing to report
        Assert.False(vm.HasStatus);
    }

    [Fact]
    public void A_check_the_updater_refuses_reports_the_reason_and_does_not_say_checking()
    {
        var updates = new ThrowingUpdates();
        var vm = new UpdatesViewModel(updates, new ImmediateDispatcher(), _errors.Add);
        vm.CheckCommand.Execute(null);
        Assert.Equal(["The updater has not started yet."], _errors);
        Assert.False(vm.HasStatus);
    }

    /// <summary>Available, but the check itself is refused (the updater has not started).</summary>
    private sealed class ThrowingUpdates : IUpdateService
    {
        public Capability Availability => Capability.Yes;
        public Task<UpdateInfo?> CheckAsync(CancellationToken ct = default) => Task.FromResult<UpdateInfo?>(null);
        public bool CanCheckInteractively => true;
        public void CheckInteractively() => throw new InvalidOperationException("The updater has not started yet.");
        public bool AutomaticChecks { get; set; }
        public bool AutomaticDownloads => false;
        public event EventHandler<UpdateStatus>? StatusChanged { add { } remove { } }
    }

    [Fact]
    public void The_switch_round_trips_through_the_updater()
    {
        var updates = new FakeUpdates();
        var vm = Make(updates);
        Assert.True(vm.AutomaticChecks); // Sparkle's default from Info.plist: on

        vm.AutomaticChecks = false;
        Assert.False(updates.AutomaticChecks);
        Assert.Equal(1, updates.AutomaticChecksWrites);

        updates.AutomaticChecks = true; // changed elsewhere (Sparkle's own prompt)
        vm.Refresh();
        Assert.True(vm.AutomaticChecks);
        Assert.Equal(2, updates.AutomaticChecksWrites); // the refresh read it without writing it back
    }

    [Fact]
    public void Silent_download_with_checks_off_is_called_out_and_clears_when_checks_go_back_on()
    {
        var updates = new FakeUpdates { AutomaticDownloads = true };
        var vm = Make(updates);
        Assert.False(vm.DownloadsWaitForChecks);

        vm.AutomaticChecks = false;
        Assert.True(vm.DownloadsWaitForChecks);

        vm.AutomaticChecks = true;
        Assert.False(vm.DownloadsWaitForChecks);
    }

    [Theory]
    [InlineData(UpdateStatusKind.Found, "1.1.0", null, "Version 1.1.0 is available.")]
    [InlineData(UpdateStatusKind.UpToDate, null, "You're up to date!", "Stem Splitter is up to date.")]
    [InlineData(UpdateStatusKind.Downloaded, "1.1.0", null, "Version 1.1.0 has downloaded and installs when you quit Stem Splitter.")]
    [InlineData(UpdateStatusKind.Failed, null, "The update is improperly signed.", "The update check failed: The update is improperly signed.")]
    public void Status_events_reach_the_view_model_as_a_sentence(UpdateStatusKind kind, string? version, string? message, string expected)
    {
        var updates = new FakeUpdates();
        var vm = Make(updates);
        Assert.False(vm.HasStatus);

        updates.Raise(new UpdateStatus(kind, version, message));

        Assert.True(vm.HasStatus);
        Assert.Equal(expected, vm.StatusText);
    }

    [Fact]
    public void A_cycle_ending_keeps_the_last_sentence()
    {
        var updates = new FakeUpdates();
        var vm = Make(updates);
        updates.Raise(new UpdateStatus(UpdateStatusKind.Found, Version: "1.1.0"));
        updates.Raise(new UpdateStatus(UpdateStatusKind.Finished));
        Assert.Equal("Version 1.1.0 is available.", vm.StatusText);
    }

    [Fact]
    public void An_updater_that_stops_working_greys_out_the_menu_with_its_reason()
    {
        var updates = new FakeUpdates();
        var vm = Make(updates);
        updates.Availability = Capability.No("Sparkle could not start: the feed is not valid.");
        updates.Raise(new UpdateStatus(UpdateStatusKind.Failed, Message: "Sparkle could not start: the feed is not valid."));

        Assert.False(vm.MenuEnabled);
        Assert.Equal("Sparkle could not start: the feed is not valid.", vm.MenuToolTip);
    }

    [Fact]
    public void Opening_settings_reads_the_updater_again_and_disposing_stops_listening()
    {
        var updates = new FakeUpdates();
        var mock = new MockSession();
        var vm = new MainWindowViewModel(mock, mock, new ImmediateDispatcher(), mock.Scenario, updates: updates);
        Assert.True(vm.Updates.AutomaticChecks);

        updates.AutomaticChecks = false;
        vm.Settings.IsOpen = true;
        Assert.False(vm.Updates.AutomaticChecks);

        Assert.Equal(1, updates.Listeners);
        vm.Dispose();
        Assert.Equal(0, updates.Listeners);
    }
}
