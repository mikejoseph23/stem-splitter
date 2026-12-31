using StemSplitter.Core.Commands;
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;
using StemSplitter.ViewModels.Commands;
using StemSplitter.ViewModels.Mock;

namespace StemSplitter.ViewModels.Tests;

/// <summary>
/// The model setup in the first-run and Settings sheet (D8), against the mock, which answers <c>models.list</c> and
/// <c>models.install</c> as the real commands do (the consent rule, the four steps, failures by code, cancel).
/// </summary>
public class ModelSetupViewModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 22, 41, 0, TimeSpan.Zero);

    private static (MockSession Mock, MainWindowViewModel Vm, ModelSetupViewModel Setup) Make(MockScenario? scenario = null)
    {
        var mock = new MockSession(scenario ?? new MockScenario { ModelMissing = true }, () => Now);
        var vm = new MainWindowViewModel(mock, mock, new ImmediateDispatcher(), mock.Scenario, () => Now);
        return (mock, vm, vm.Settings.ModelSetup);
    }

    [Fact]
    public async Task A_fresh_data_root_asks_first_and_shows_what_it_asks_about()
    {
        var (mock, vm, setup) = Make();
        await vm.Settings.Open();

        Assert.Equal(ModelSetupState.AskConsent, setup.State);
        Assert.True(setup.IsAskingConsent);
        Assert.Equal("https://dl.fbaipublicfiles.com/demucs/hybrid_transformer/955717e8-8726e21a.th", setup.SourceUrl); // names the source
        Assert.Contains("about 84 MB", setup.WhatHappens);
        Assert.Contains("Meta's server", setup.WhatHappens);
        Assert.Contains("not covered by the MIT license", setup.AuthorStatement);           // the author's own words
        Assert.Contains("provided only for scientific purposes", setup.AuthorStatement);
        Assert.Contains("Défossez", setup.AuthorAttribution);
        Assert.Contains("not ours", setup.NotOurs);
        Assert.DoesNotContain(UiCommandNames.ModelsInstall, mock.Log);                     // asking fetches nothing
    }

    [Fact]
    public async Task The_statement_link_opens_the_authors_page()
    {
        var (_, vm, setup) = Make();
        await vm.Settings.Open();
        string? opened = null;
        setup.OpenLink = url => { opened = url; return Task.CompletedTask; };
        await setup.OpenStatementCommand.ExecuteAsync(null);
        Assert.Equal("https://github.com/facebookresearch/demucs/issues/327", opened);
    }

    [Fact]
    public async Task The_setup_link_shows_the_question_and_agrees_to_nothing()
    {
        var (mock, vm, setup) = Make();
        await vm.ShowSetup();
        Assert.True(vm.Settings.IsOpen);
        Assert.Equal(SettingsPane.ModelAndSongs, vm.Settings.Pane);
        Assert.Equal(ModelSetupState.AskConsent, setup.State);
        await vm.ShowSetup(); // twice is the same as once
        Assert.Equal(ModelSetupState.AskConsent, setup.State);
        Assert.DoesNotContain(UiCommandNames.ModelsInstall, mock.Log);
    }

    [Fact]
    public async Task The_setup_link_shows_nothing_once_the_model_is_there()
    {
        var (_, vm, _) = Make(new MockScenario());
        await vm.ShowSetup();
        Assert.False(vm.Settings.IsOpen);
    }

    private static void ShowsSetup(MockSession mock, MainWindowViewModel vm)
    {
        Assert.True(vm.Settings.IsOpen);
        Assert.Equal(SettingsPane.ModelAndSongs, vm.Settings.Pane);
        Assert.False(vm.Library.IsOpen);
        Assert.False(vm.Live.IsPickerOpen);
        Assert.Contains("one-time download", vm.AlertText);
        Assert.False(vm.AlertOffersFile); // another file would not help
        Assert.DoesNotContain(UiCommandNames.ModelsInstall, mock.Log); // nothing is fetched without the person's press
    }

    [Fact]
    public async Task Opening_a_song_with_no_model_shows_the_setup_and_downloads_nothing()
    {
        var (mock, vm, setup) = Make();
        await vm.OpenPath("/m/Song.mp3");
        ShowsSetup(mock, vm);
        Assert.Equal(ModelSetupState.AskConsent, setup.State);

        await setup.AcceptCommand.ExecuteAsync(null);
        Assert.False(vm.HasAlert); // the message goes once the model is there
        await vm.Settings.Close();
        await vm.OpenPath("/m/Song.mp3");
        Assert.False(vm.HasAlert);
        Assert.False(vm.Settings.IsOpen);
        Assert.NotNull(mock.Current.Track);
    }

    [Fact]
    public async Task An_unfinished_library_song_with_no_model_shows_the_setup()
    {
        var (mock, vm, _) = Make(new MockScenario());
        await vm.OpenPath("/m/Half.mp3"); // just begun
        mock.Scenario.ModelMissing = true;
        await vm.Library.Open();
        await vm.Library.Items.First(i => !i.IsComplete).LoadCommand.ExecuteAsync(null);
        mock.Advance(0.1);
        ShowsSetup(mock, vm);
    }

    [Fact]
    public async Task Listening_live_with_no_model_shows_the_setup_instead_of_the_picker()
    {
        var (mock, vm, _) = Make();
        await vm.Live.OpenPicker();
        ShowsSetup(mock, vm);
    }

    [Fact]
    public async Task With_the_model_installed_a_song_splits_as_before()
    {
        var (mock, vm, _) = Make(new MockScenario());
        await vm.OpenPath("/m/Song.mp3");
        Assert.False(vm.Settings.IsOpen);
        Assert.False(vm.HasAlert);
        Assert.NotNull(mock.Current.Track);
        await vm.Live.OpenPicker();
        Assert.True(vm.Live.IsPickerOpen);
        Assert.False(vm.Settings.IsOpen);
    }

    [Fact]
    public async Task A_song_opened_while_the_model_is_set_up_shows_that_setup_and_starts_no_other()
    {
        var (mock, vm, setup) = Make(new MockScenario { ModelMissing = true, ModelSetupHoldAt = 0.48 });
        await vm.Settings.Open();
        var running = setup.AcceptCommand.ExecuteAsync(null);
        await vm.Settings.Close();

        await vm.OpenPath("/m/Song.mp3");
        await vm.OpenPath("/m/Other.mp3");

        Assert.True(vm.Settings.IsOpen);
        Assert.Equal(SettingsPane.ModelAndSongs, vm.Settings.Pane);
        Assert.Equal(ModelSetupState.Working, setup.State);
        Assert.Single(mock.Log, l => l == UiCommandNames.ModelsInstall);
        setup.CancelCommand.Execute(null);
        await running;
    }

    [Fact]
    public async Task A_song_opened_after_Not_now_asks_again_and_agrees_to_nothing()
    {
        var (mock, vm, setup) = Make();
        await vm.Settings.Open();
        setup.DeclineCommand.Execute(null);
        await vm.Settings.Close();
        await vm.OpenPath("/m/Song.mp3");
        ShowsSetup(mock, vm);
        Assert.Equal(ModelSetupState.AskConsent, setup.State);
    }

    [Fact]
    public async Task The_setup_says_its_steps_and_its_end_to_a_screen_reader_but_not_every_percent()
    {
        var (_, vm, setup) = Make();
        await vm.Settings.Open();
        var said = new List<string>();
        setup.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(setup.Spoken)) said.Add(setup.Spoken); };
        await setup.AcceptCommand.ExecuteAsync(null);
        Assert.StartsWith("Setting up the model", said[0]);
        Assert.Equal("The htdemucs model is set up.", said[^1]);
        Assert.InRange(said.Count, 3, 12);
        Assert.All(setup.Steps, s => Assert.Equal($"{s.Title}: done", s.SpokenName));
    }

    [Fact]
    public async Task A_failed_setup_is_said_to_a_screen_reader()
    {
        var (_, vm, setup) = Make(new MockScenario { ModelMissing = true, ModelSetupFailure = "network" });
        await vm.Settings.Open();
        await setup.AcceptCommand.ExecuteAsync(null);
        Assert.Equal(ModelSetupState.Failed, setup.State);
        Assert.Contains(setup.ErrorTitle, setup.Spoken);
    }

    [Fact]
    public async Task Not_now_records_nothing_and_leaves_a_clear_no_model_state()
    {
        var (mock, vm, setup) = Make();
        await vm.Settings.Open();

        setup.DeclineCommand.Execute(null);
        Assert.Equal(ModelSetupState.Declined, setup.State);
        Assert.Null(mock.Scenario.ModelConsentUtc);
        Assert.DoesNotContain(UiCommandNames.ModelsInstall, mock.Log);

        await vm.Settings.Check(); // checking again keeps saying no model, rather than asking again at once
        Assert.Equal(ModelSetupState.Declined, setup.State);

        setup.ReconsiderCommand.Execute(null);
        Assert.Equal(ModelSetupState.AskConsent, setup.State);
    }

    [Fact]
    public async Task Agreeing_records_the_yes_through_the_command_and_walks_to_a_ready_model()
    {
        var (mock, vm, setup) = Make();
        await vm.Settings.Open();
        Assert.False(vm.Settings.Model!.Ok);

        await setup.AcceptCommand.ExecuteAsync(null);

        Assert.Equal(Now, mock.Scenario.ModelConsentUtc); // recorded by models.install with accept, not by the view model
        Assert.Equal(ModelSetupState.Installed, setup.State);
        Assert.All(setup.Steps, s => Assert.True(s.IsDone));
        Assert.Equal(1, setup.Progress);
        Assert.True(vm.Settings.Model!.Ok); // the sheet checked the computer again
        Assert.Equal("The htdemucs model is ready and runs on Core ML.", setup.ReadySummary);
        Assert.StartsWith($"Built on {PlatformWording.ThisComputer()} on ", setup.BuiltText);
        Assert.EndsWith(" 2026 from the weights downloaded from Meta's server.", setup.BuiltText);
        Assert.Contains("You agreed to the download from Meta's server on", setup.ConsentText);
        Assert.True(setup.CanRebuild);
        Assert.False(setup.RestartNeeded);
    }

    [Fact]
    public async Task Progress_shows_the_step_and_the_bytes_and_cancel_pauses_with_what_is_downloaded()
    {
        var (mock, vm, setup) = Make(new MockScenario { ModelMissing = true, ModelSetupHoldAt = 0.48 });
        await vm.Settings.Open();

        var running = setup.AcceptCommand.ExecuteAsync(null);
        Assert.Equal(ModelSetupState.Working, setup.State);
        Assert.True(setup.Steps[0].IsActive);
        Assert.True(setup.Steps[1].IsPending);
        Assert.InRange(setup.Progress, 0.38, 0.41); // 48 % of the download is 38 % of the whole setup
        Assert.StartsWith("Downloading from Meta's server: 4", setup.ProgressText);
        Assert.EndsWith(" of 84.1 MB", setup.ProgressText);
        Assert.Equal("84.1 MB from Meta's server", setup.Steps[0].Detail);
        Assert.True(setup.CancelCommand.CanExecute(null));
        Assert.False(setup.AcceptCommand.CanExecute(null));

        setup.CancelCommand.Execute(null);
        await running;

        Assert.Equal(ModelSetupState.Paused, setup.State);
        Assert.True(setup.PartialBytes > 0);
        Assert.StartsWith("42.0 of 84.1 MB are downloaded", setup.PartialText);
        Assert.Equal("Resume", setup.SetUpText);

        mock.Scenario.ModelSetupHoldAt = null;
        await setup.SetUpCommand.ExecuteAsync(null); // the yes is recorded: resume needs no second one
        Assert.Equal(ModelSetupState.Installed, setup.State);
    }

    [Theory]
    [InlineData("network", ModelStoreErrorKind.Network, 0, "could not reach Meta's server")]
    [InlineData("sourceGone", ModelStoreErrorKind.SourceGone, 0, "says the model file is gone")]
    [InlineData("diskFull", ModelStoreErrorKind.DiskFull, 0, "needs about 300 MB free")]
    [InlineData("hashMismatch", ModelStoreErrorKind.HashMismatch, 1, "fingerprint (SHA-256)")]
    public async Task Each_failure_is_said_plainly_marks_its_step_and_can_be_tried_again(string code, ModelStoreErrorKind kind, int failedStep, string words)
    {
        var (_, vm, setup) = Make(new MockScenario { ModelMissing = true, ModelSetupFailure = code });
        await vm.Settings.Open();

        await setup.AcceptCommand.ExecuteAsync(null);

        Assert.Equal(ModelSetupState.Failed, setup.State);
        Assert.Equal(kind, setup.ErrorKind);
        Assert.Equal(ModelSetupNotice.ErrorTitle(kind), setup.ErrorTitle);
        Assert.Contains(words, setup.ErrorMessage);
        Assert.True(setup.HasErrorDetail); // the technical sentence, small, for a report
        Assert.True(setup.Steps[failedStep].IsFailed);
        Assert.True(setup.ShowsSteps);

        await vm.Settings.Check(); // checking again keeps the reason on screen
        Assert.Equal(ModelSetupState.Failed, setup.State);

        await setup.RetryCommand.ExecuteAsync(null);
        Assert.Equal(ModelSetupState.Installed, setup.State);
    }

    [Fact]
    public async Task A_failure_while_the_sheet_is_closed_reaches_the_alert_bar()
    {
        var (mock, vm, setup) = Make(new MockScenario { ModelMissing = true, ModelSetupHoldAt = 0.2 });
        await vm.Settings.Open();
        var running = setup.AcceptCommand.ExecuteAsync(null);
        await vm.Settings.Close();
        mock.Scenario.ModelSetupHoldAt = null;
        setup.CancelCommand.Execute(null);
        await running;

        mock.Scenario.ModelSetupFailure = "network";
        await setup.SetUpCommand.ExecuteAsync(null);
        Assert.Equal(ModelSetupState.Failed, setup.State);
        Assert.StartsWith("The download stopped.", vm.AlertText);
    }

    [Fact]
    public async Task A_yes_that_has_gone_brings_the_consent_step_back()
    {
        var (mock, vm, setup) = Make(new MockScenario { ModelMissing = true, ModelConsentUtc = Now.AddDays(-1) });
        await vm.Settings.Open();
        Assert.Equal(ModelSetupState.NotInstalled, setup.State);
        Assert.Equal("Set up the model", setup.SetUpText);

        mock.Scenario.ModelConsentUtc = null; // revoked meanwhile (another client, a new data root)
        await setup.SetUpCommand.ExecuteAsync(null);

        Assert.Equal(ModelSetupState.AskConsent, setup.State);
        Assert.Null(mock.Scenario.ModelConsentUtc);
    }

    [Fact]
    public async Task Settings_show_the_installed_model_and_its_source_and_rebuild_it()
    {
        var (mock, vm, setup) = Make(new MockScenario { ModelConsentUtc = Now.AddDays(-3) });
        await vm.Settings.Open();

        Assert.Equal(ModelSetupState.Installed, setup.State);
        Assert.Equal("https://dl.fbaipublicfiles.com/demucs/hybrid_transformer/955717e8-8726e21a.th", setup.SourceUrl);
        Assert.StartsWith($"Built on {PlatformWording.ThisComputer()} on ", setup.BuiltText);
        Assert.NotEmpty(setup.ConsentText);

        mock.Scenario.ModelSetupHoldAt = 0.5;
        var rebuilding = setup.RebuildCommand.ExecuteAsync(null);
        Assert.Equal(ModelSetupState.Working, setup.State);
        Assert.Equal("Building the model again", setup.WorkingHeading);
        mock.Scenario.ModelSetupHoldAt = null;
        setup.CancelCommand.Execute(null);
        await rebuilding;
        Assert.Equal(ModelSetupState.Installed, setup.State); // a stopped rebuild leaves the working model

        await setup.RebuildCommand.ExecuteAsync(null);
        Assert.Equal(ModelSetupState.Installed, setup.State);
        Assert.Contains(UiCommandNames.ModelsInstall, mock.Log);
    }

    [Fact]
    public async Task Progress_from_another_thread_goes_through_the_dispatcher_and_late_reports_are_dropped()
    {
        var mock = new MockSession(new MockScenario { ModelMissing = true }, () => Now);
        var dispatcher = new QueueDispatcher();
        var settings = new SettingsViewModel(new BusClient(mock), _ => { }, dispatcher);
        var setup = settings.ModelSetup;
        await setup.Refresh();

        dispatcher.OnUiThread = false; // the command reports from its own thread
        await setup.AcceptCommand.ExecuteAsync(null);
        Assert.Equal(ModelSetupState.Installed, setup.State);
        Assert.NotEmpty(dispatcher.Queue);

        dispatcher.RunAll(); // reports queued during the run arrive after it finished: they must not reopen it
        Assert.Equal(ModelSetupState.Installed, setup.State);
        Assert.Equal(1, setup.Progress);
    }

    private sealed class QueueDispatcher : IUiDispatcher
    {
        public bool OnUiThread { get; set; } = true;
        public Queue<Action> Queue { get; } = new();
        public bool CheckAccess() => OnUiThread;
        public void Post(Action action) => Queue.Enqueue(action);
        public Task InvokeAsync(Action action) { action(); return Task.CompletedTask; }
        public void RunAll() { while (Queue.Count > 0) Queue.Dequeue()(); }
    }
}
