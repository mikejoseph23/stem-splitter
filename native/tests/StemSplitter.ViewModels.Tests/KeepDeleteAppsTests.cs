#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.LocalApi;
using StemSplitter.TestSupport;
using StemSplitter.ViewModels.Commands;
using StemSplitter.ViewModels.Display;
using StemSplitter.ViewModels.State;

namespace StemSplitter.ViewModels.Tests;

/// <summary>The library drawer's Keep, space line and delete question, and the apps in Settings.</summary>
public class KeepDeleteAppsTests
{
    private const long GiB = 1L << 30;

    private static TrackInfo Song(string id, bool kept = false, bool shared = false, bool ownWork = false, bool live = false, bool done = true, double gb = 0) => new()
    {
        Id = id, Title = "Song " + id, Kind = live ? "capture" : "file", Sources = ["vocals"], NumSamples = 441_000, Duration = 10,
        NumChunks = 2, ChunksReady = [true, done], Complete = done, Kept = kept, Shared = shared, OwnWork = ownWork, Bytes = (long)(gb * GiB),
    };

    /// <summary>A small library that does what the commands say, and can hold a command back or refuse it.</summary>
    private sealed class Library : ICommandBus
    {
        public List<TrackInfo> Songs { get; set; } = [];
        public List<AllowedAppInfo> Apps { get; } = [];
        public string? Notice { get; set; }
        public long Limit { get; init; } = 20 * GiB;
        public string? Refuse { get; set; }
        public Dictionary<string, TaskCompletionSource> Hold { get; } = [];
        public List<string> Asked { get; } = [];
        public IReadOnlyList<CommandSpec> Catalog { get; } = [];

        public async Task<JsonElement> ExecuteAsync(string name, JsonElement args, IProgress<CommandProgress>? progress, CancellationToken ct)
        {
            Asked.Add(name);
            string? Id() => args.GetProperty("id").GetString();
            object result = new { };
            if (name == "library.list")
            {
                bool sized = Songs.Any(t => t.Bytes > 0);
                long kept = sized ? Songs.Where(t => t.Kept).Sum(t => t.Bytes) : 31 * GiB / 5, other = sized ? Songs.Where(t => !t.Kept).Sum(t => t.Bytes) : 59 * GiB / 5;
                result = new { tracks = Songs.ToList(), notice = Notice, space = new { keptBytes = kept, otherBytes = other, maxBytes = Limit } };
            }
            if (name == "apps.list") result = new { apps = Apps.ToList() };
            var answer = JsonSerializer.SerializeToElement(result, BusClient.Json);
            if (Hold.TryGetValue(name, out var hold)) await hold.Task;
            if (Refuse is not null && (name == "library.keep" || name == "library.delete")) return CommandJson.Error(Refuse);
            if (name == "library.keep")
            {
                int at = Songs.FindIndex(t => t.Id == Id());
                Songs[at] = Songs[at] with { Kept = args.GetProperty("on").GetBoolean() };
            }
            if (name == "library.delete") Songs.RemoveAll(t => t.Id == Id());
            if (name == "apps.remove") Apps.RemoveAll(a => a.Id == Id());
            return answer;
        }
    }

    private static async Task<MainWindowViewModel> Open(Library library)
    {
        var vm = new MainWindowViewModel(library, new OfflineSession(), new ImmediateDispatcher());
        await vm.Library.Open();
        return vm;
    }

    [Fact]
    public async Task Keep_ticks_at_once_and_an_older_reading_does_not_take_the_tick_away()
    {
        var library = new Library { Songs = [Song("a", done: false), Song("b")] }; // a is being split
        using var vm = await Open(library);
        var row = vm.Library.Items[0];
        Assert.True(row.CanKeep);

        var reading = library.Hold["library.list"] = new TaskCompletionSource();
        var refresh = vm.Library.Refresh(); // began before the click
        var keep = row.KeepCommand.ExecuteAsync(null);
        Assert.True(row.IsKept);
        reading.SetResult();
        await refresh;
        await keep;
        Assert.Same(row, vm.Library.Items[0]);
        Assert.True(row.ShowsKept);
        Assert.True(library.Songs[0].Kept);

        await row.KeepCommand.ExecuteAsync(null);
        Assert.False(row.IsKept);
        Assert.False(library.Songs[0].Kept);
    }

    [Fact]
    public async Task A_refused_Keep_goes_back_to_what_it_was()
    {
        var library = new Library { Songs = [Song("a", kept: true)], Refuse = "Busy." };
        using var vm = await Open(library);
        await vm.Library.Items[0].KeepCommand.ExecuteAsync(null);
        Assert.True(vm.Library.Items[0].IsKept);
    }

    [Fact]
    public async Task A_live_session_has_no_Keep_and_no_Kept_mark()
    {
        using var vm = await Open(new Library { Songs = [Song("live1", kept: true, live: true)] });
        Assert.False(vm.Library.Items[0].CanKeep);
        Assert.False(vm.Library.Items[0].ShowsKept);
    }

    [Fact]
    public async Task A_split_that_goes_on_leaves_the_row_and_its_open_question_alone()
    {
        var library = new Library { Songs = [Song("a", done: false), Song("b")] };
        using var vm = await Open(library);
        var row = vm.Library.Items[0];
        row.AskDeleteCommand.Execute(null);
        library.Songs = [Song("new"), Song("a")];
        await vm.Library.Refresh();
        Assert.Equal(["new", "a"], vm.Library.Items.Select(i => i.Track.Id));
        Assert.Same(row, vm.Library.Items[1]);
        Assert.True(row.IsConfirmingDelete);
        Assert.True(row.IsComplete);
    }

    [Fact]
    public async Task The_heading_is_the_space_or_what_is_wrong_and_an_empty_library_has_none()
    {
        var library = new Library { Songs = [Song("a")] };
        using var vm = await Open(library);
        Assert.Equal("Kept: 6.2 GB. Other songs: 11.8 of 20 GB.", vm.Library.Heading);
        Assert.Contains("20 GB", vm.Library.HeadingTip);

        library.Notice = "Not enough room.";
        await vm.Library.Refresh();
        Assert.Equal("Not enough room.", vm.Library.Heading);
        Assert.Null(vm.Library.HeadingTip);

        library.Notice = null;
        library.Songs = [];
        await vm.Library.Refresh();
        Assert.Null(vm.Library.Heading);
    }

    // ---- the review of the kept songs ----

    private static string[] Ids(LibraryViewModel library) => library.Rows.Select(i => i.Track.Id).ToArray();

    /// <summary>In the order they were opened: 23.5 GB kept, live session included, and 1 GB not kept.</summary>
    private static Library Full() => new()
    {
        Songs =
        [
            Song("new", gb: 1), Song("small", kept: true, gb: 0.5), Song("live", kept: true, live: true, gb: 8),
            Song("work", kept: true, ownWork: true, gb: 5), Song("big", kept: true, gb: 10),
        ],
    };

    private static async Task<MainWindowViewModel> Review(Library library)
    {
        var vm = await Open(library);
        vm.Library.ToggleReviewCommand.Execute(null);
        return vm;
    }

    [Theory]
    [InlineData(20, 0, false)]
    [InlineData(20, 1, true)]
    [InlineData(2, 0, false)]
    [InlineData(2, 1, true)]
    public async Task The_line_speaks_up_only_when_kept_songs_use_more_than_the_limit(int limit, long more, bool warns)
    {
        var library = new Library { Limit = limit * GiB, Songs = [Song("a", gb: 50), Song("b", kept: true) with { Bytes = limit * GiB + more }] };
        using var vm = await Open(library);
        string usual = $"Kept: {limit} GB. Other songs: 50 of {limit} GB.";
        Assert.Equal(warns ? $"Your kept songs take up {limit} GB." : usual, vm.Library.Heading);
        Assert.Equal(warns, vm.Library.ShowsHeadingLink);
        Assert.Equal(warns, vm.Library.HeadingTip!.StartsWith(usual, StringComparison.Ordinal)); // the figures move to the tooltip
        Assert.EndsWith("Kept ones never are.", vm.Library.HeadingTip);
        Assert.Equal(["a", "b"], Ids(vm.Library));
    }

    [Fact]
    public async Task The_review_lists_the_kept_songs_largest_first_and_goes_back()
    {
        using var vm = await Review(Full());
        Assert.Equal(["big", "live", "work", "small"], Ids(vm.Library));
        Assert.Equal("Your kept songs, largest first: 23.5 GB.", vm.Library.Heading);
        Assert.Equal("Show all songs", vm.Library.HeadingLink);
        Assert.True(vm.Library.ShowsReviewHint);
        Assert.Equal(["10 GB", "8 GB", "5 GB", "512 MB"], vm.Library.Rows.Select(i => i.Size));
        Assert.Equal([null, "Only copy", null, null], vm.Library.Rows.Select(i => i.ReviewMark));
        Assert.Equal("10 GB, kept.", vm.Library.Rows[0].ReviewHelp);
        Assert.Equal("8 GB, live session, only copy.", vm.Library.Rows[1].ReviewHelp);

        vm.Library.ToggleReviewCommand.Execute(null);
        Assert.Equal(["new", "small", "live", "work", "big"], Ids(vm.Library));
        Assert.Equal("Your kept songs take up 23.5 GB.", vm.Library.Heading);
        Assert.False(vm.Library.ShowsReviewHint);
        Assert.All(vm.Library.Rows, i => Assert.Null(i.ReviewMark));
        Assert.All(vm.Library.Rows, i => Assert.Null(i.ReviewHelp));
    }

    [Fact]
    public async Task Closing_the_drawer_or_opening_a_song_ends_the_review()
    {
        using var vm = await Review(Full());
        vm.CloseOverlays();
        Assert.False(vm.Library.IsReviewing);
        await vm.Library.Open();
        Assert.Equal(5, vm.Library.Rows.Count);
        vm.Library.ToggleReviewCommand.Execute(null);
        vm.Library.IsOpen = false;
        Assert.False(vm.Library.IsReviewing);
    }

    [Fact]
    public async Task The_order_holds_while_the_library_is_read_again_and_a_newly_kept_song_comes_in_by_its_size()
    {
        var library = Full();
        using var vm = await Review(library);
        var rows = vm.Library.Rows.ToList();
        rows[2].AskDeleteCommand.Execute(null);
        // Another app opened, grew and kept songs meanwhile.
        library.Songs = [Song("small", kept: true, gb: 9), Song("new", kept: true, gb: 6), .. library.Songs.Where(t => t.Id is "big" or "live" or "work")];
        await vm.Library.Refresh();
        Assert.Equal(["big", "live", "new", "work", "small"], Ids(vm.Library));
        Assert.Same(rows[2], vm.Library.Rows[3]);
        Assert.True(rows[2].IsConfirmingDelete);
        Assert.Equal("9 GB", rows[3].Size);
        Assert.Equal("Your kept songs, largest first: 38 GB.", vm.Library.Heading);
        Assert.Equal("6 GB, kept.", vm.Library.Rows[2].ReviewHelp);
    }

    [Fact]
    public async Task A_song_no_longer_kept_stays_in_its_place_says_what_can_happen_and_can_be_kept_again()
    {
        var library = Full();
        using var vm = await Review(library);
        var big = vm.Library.Rows[0];
        var work = vm.Library.Rows[2];
        await big.KeepCommand.ExecuteAsync(null);
        await work.KeepCommand.ExecuteAsync(null);
        await vm.Library.Refresh();
        Assert.Equal(["big", "live", "work", "small"], Ids(vm.Library));
        Assert.Equal("May be cleaned up", big.ReviewMark);
        Assert.Contains("reach 20 GB", big.ReviewMarkTip);
        Assert.StartsWith("10 GB. May be cleaned up. No longer kept", big.ReviewHelp);
        Assert.Equal("Not kept, but has your own work", work.ReviewMark); // the clean-up never takes it
        Assert.Contains("never cleaned up", work.ReviewMarkTip);

        // Under the limit now, and still in the review.
        Assert.True(vm.Library.IsReviewing);
        Assert.Equal("Your kept songs, largest first: 8.5 GB.", vm.Library.Heading);

        await big.KeepCommand.ExecuteAsync(null);
        Assert.Null(big.ReviewMark);
        Assert.True(big.ShowsKept);
        Assert.Equal("Your kept songs, largest first: 18.5 GB.", vm.Library.Heading);

        vm.Library.ToggleReviewCommand.Execute(null);
        Assert.Equal("Kept: 18.5 GB. Other songs: 6 of 20 GB.", vm.Library.Heading);
        Assert.False(vm.Library.ShowsHeadingLink);
    }

    [Fact]
    public async Task Deleting_every_song_leaves_an_empty_review_with_the_way_back()
    {
        var library = Full();
        using var vm = await Review(library);
        await vm.Library.Rows[0].ConfirmDeleteCommand.ExecuteAsync(null);
        Assert.Equal(["live", "work", "small"], Ids(vm.Library));
        Assert.Equal("Your kept songs, largest first: 13.5 GB.", vm.Library.Heading);
        while (vm.Library.Rows.Count > 0) await vm.Library.Rows[0].ConfirmDeleteCommand.ExecuteAsync(null);
        Assert.True(vm.Library.IsReviewing);
        Assert.Equal("Your kept songs, largest first: 0 GB.", vm.Library.Heading);
        Assert.True(vm.Library.ShowsHeadingLink);
        Assert.False(vm.Library.ShowsReviewHint);
        vm.Library.ToggleReviewCommand.Execute(null);
        Assert.Equal(["new"], Ids(vm.Library));
    }

    [Fact]
    public async Task A_song_that_could_not_be_deleted_comes_back_to_its_place_in_the_review_kept_or_not()
    {
        var library = Full();
        using var vm = await Review(library);
        await vm.Library.Rows[2].KeepCommand.ExecuteAsync(null);
        library.Refuse = "It is open.";
        await vm.Library.Rows[2].ConfirmDeleteCommand.ExecuteAsync(null);
        Assert.Equal(["big", "live", "work", "small"], Ids(vm.Library));
        Assert.Equal("Not kept, but has your own work", vm.Library.Rows[2].ReviewMark);
    }

    [Fact]
    public async Task What_is_wrong_comes_first_and_leaves_the_link_and_the_total()
    {
        var library = Full();
        library.Notice = "Not enough room.";
        using var vm = await Open(library);
        Assert.Equal("Not enough room.", vm.Library.Heading);
        Assert.True(vm.Library.ShowsHeadingLink);
        Assert.Null(vm.Library.ReviewNotice);
        vm.Library.ToggleReviewCommand.Execute(null);
        Assert.Equal("Not enough room.", vm.Library.ReviewNotice);
        Assert.Equal("Your kept songs, largest first: 23.5 GB.", vm.Library.Heading);
    }

    [Theory]
    [InlineData(0, "0 MB")]
    [InlineData(1, "1 MB")]
    [InlineData(724L << 20, "724 MB")]
    [InlineData(1000L << 20, "1 GB")]
    [InlineData(14 * GiB / 5, "2.8 GB")]
    public void A_songs_size_counts_1024_like_the_limit(long bytes, string text) => Assert.Equal(text, Format.DiskSize(bytes));

    [Theory]
    [InlineData(0, "0")]
    [InlineData(1, "0.1")]
    [InlineData(20 * GiB, "20")]
    [InlineData(31 * GiB / 5, "6.2")]
    public void Space_is_written_in_gigabytes(long bytes, string text) => Assert.Equal(text, Format.Gigabytes(bytes));

    [Theory]
    [InlineData(false, false, false, "Delete the stems of “Song x”?")]
    [InlineData(false, false, true, "Delete the stems of “Song x”?")]
    [InlineData(false, true, false, "Delete “Song x” from Stem Splitter and Play Music Online? If it is playing in either app, it stops.")]
    [InlineData(false, true, true, "Delete “Song x” from Stem Splitter and Play Music Online? The parts you added and your saved versions are deleted too. If it is playing in either app, it stops.")]
    [InlineData(true, true, false, "Delete the recorded session “Song x” from Stem Splitter and Play Music Online? Its stems are the only copy.")]
    [InlineData(true, true, true, "Delete the recorded session “Song x” from Stem Splitter and Play Music Online? The parts you added and your saved versions are deleted too. Its stems are the only copy.")]
    public async Task The_delete_question_names_Play_Music_Online_only_for_its_songs(bool live, bool shared, bool ownWork, string text)
    {
        using var vm = await Open(new Library { Songs = [Song("x", live: live, shared: shared, ownWork: ownWork)] });
        if (shared) Assert.Equal(text, vm.Library.Items[0].DeletePrompt);
        else Assert.StartsWith(text, vm.Library.Items[0].DeletePrompt); // the text of every version so far
        if (!shared) Assert.DoesNotContain("Play Music Online", vm.Library.Items[0].DeletePrompt);
    }

    [Fact]
    public async Task Esc_and_Cancel_take_back_the_question_and_leave_the_drawer_open()
    {
        var library = new Library { Songs = [Song("a")] };
        using var vm = await Open(library);
        var row = vm.Library.Items[0];
        row.AskDeleteCommand.Execute(null);
        vm.CloseOverlays();
        Assert.False(row.IsConfirmingDelete);
        Assert.True(vm.Library.IsOpen);
        row.AskDeleteCommand.Execute(null);
        row.CancelDeleteCommand.Execute(null);
        Assert.False(row.IsConfirmingDelete);
        Assert.DoesNotContain("library.delete", library.Asked);
        vm.CloseOverlays();
        Assert.False(vm.Library.IsOpen);
    }

    [Fact]
    public async Task A_song_being_deleted_is_gone_at_once_and_stays_gone()
    {
        var library = new Library { Songs = [Song("a"), Song("b")] };
        using var vm = await Open(library);
        var held = library.Hold["library.delete"] = new TaskCompletionSource(); // a split has to stop first
        var delete = vm.Library.Items[0].ConfirmDeleteCommand.ExecuteAsync(null);
        Assert.Equal(["b"], vm.Library.Items.Select(i => i.Track.Id));
        await vm.Library.Refresh(); // the folder is still there
        Assert.Equal(["b"], vm.Library.Items.Select(i => i.Track.Id));
        held.SetResult();
        await delete;
        Assert.Equal(["b"], vm.Library.Items.Select(i => i.Track.Id));
    }

    [Fact]
    public async Task A_song_that_could_not_be_deleted_comes_back()
    {
        using var vm = await Open(new Library { Songs = [Song("a"), Song("b")], Refuse = "It is open." });
        await vm.Library.Items[0].ConfirmDeleteCommand.ExecuteAsync(null);
        Assert.Equal(["a", "b"], vm.Library.Items.Select(i => i.Track.Id));
    }

    [Fact]
    public async Task Settings_lists_apps_only_while_one_is_allowed_and_Remove_works_at_once()
    {
        var library = new Library();
        using var vm = await Open(library);
        await vm.Settings.RefreshApps();
        Assert.False(vm.Settings.HasAllowedApps);

        library.Apps.Add(new AllowedAppInfo("com.example", "Play Music Online", new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero)));
        await vm.Settings.RefreshApps();
        Assert.True(vm.Settings.HasAllowedApps);
        var app = Assert.Single(vm.Settings.AllowedApps);
        Assert.Equal("Play Music Online", app.Name);
        Assert.Equal("Allowed on 25 Dec 2026", app.AllowedText);

        await app.RemoveCommand.ExecuteAsync(null);
        Assert.Empty(library.Apps);
        await vm.Settings.RefreshApps(); // the app's own list changed, so it is read again
        Assert.Same(app, Assert.Single(vm.Settings.AllowedApps)); // says so until Settings closes
        Assert.Equal((true, "Removed. It can't split songs any more."), (app.IsRemoved, app.StatusText));
        await vm.Settings.Close();
        Assert.False(vm.Settings.HasAllowedApps);
    }

    [Fact]
    public async Task The_approval_question_hears_nothing_in_its_first_half_second()
    {
        var time = new ManualTime();
        var vm = new ApprovalViewModel("Play Music Online", time: time);
        vm.AllowCommand.Execute(null); // not on screen yet
        vm.Appeared();
        time.Advance(TimeSpan.FromMilliseconds(499));
        vm.AllowCommand.Execute(null);
        Assert.False(vm.Dismiss());
        Assert.False(vm.Answer.IsCompleted);
        time.Advance(TimeSpan.FromMilliseconds(1));
        vm.DontAllowCommand.Execute(null);
        vm.AllowCommand.Execute(null); // the first answer counts
        Assert.Equal(ApprovalAnswer.DontAllow, await vm.Answer);
    }
}
