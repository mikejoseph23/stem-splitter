using StemSplitter.Core.Jobs;
using StemSplitter.ViewModels.State;

namespace StemSplitter.ViewModels.Tests;

/// <summary>What is said while songs are split: rarely, once, and never what the alert bar says already.</summary>
public class SplitAnnouncerTests
{
    private DateTimeOffset _now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private string? _alert;
    private readonly List<string> _said = [];
    private readonly SplitAnnouncer _splits;

    public SplitAnnouncerTests()
    {
        _splits = new SplitAnnouncer(() => _alert, () => _now);
        _splits.PropertyChanged += (_, _) => _said.Add(_splits.Spoken);
    }

    private void Tell(string id, SplitState state, int ready = 0, int total = 20, int left = 0, string? error = null, double after = 0)
    {
        _now += TimeSpan.FromSeconds(after);
        _splits.Apply(new SplitNews(id, "Song " + id, state, ready, total, left, error));
    }

    [Fact]
    public void A_long_split_says_its_start_three_quarters_and_its_end()
    {
        for (int i = 0; i < 20; i++) Tell("A", SplitState.Splitting, i, after: 5);
        Tell("A", SplitState.Done, 20);
        Tell("A", SplitState.Done, 20); // the worker tells it twice
        Assert.Equal(["Splitting Song A into stems.", "Song A: 25% split.", "Song A: 50% split.", "Song A: 75% split.", "Song A is split. The stems are ready."], _said);
    }

    [Fact]
    public void A_quick_split_says_only_its_start_and_end()
    {
        for (int i = 0; i < 20; i++) Tell("A", SplitState.Splitting, i, after: 0.4);
        Tell("A", SplitState.Done, 20);
        Assert.Equal(["Splitting Song A into stems.", "Song A is split. The stems are ready."], _said);
    }

    [Fact]
    public void A_split_that_goes_on_does_not_say_the_quarters_it_had()
    {
        Tell("A", SplitState.Splitting, 11);
        Tell("A", SplitState.Splitting, 12, after: 30);
        Assert.Single(_said);
    }

    [Fact]
    public void Waiting_songs_are_counted_and_each_says_when_its_turn_comes()
    {
        Tell("A", SplitState.Splitting);
        Tell("B", SplitState.Queued);
        Tell("C", SplitState.Queued);
        Tell("A", SplitState.Done, 20, left: 2);
        Tell("B", SplitState.Splitting, 1);
        Tell("B", SplitState.Done, 20, left: 1);
        Assert.Equal(["Splitting Song A into stems.", "Song A is split. The stems are ready. 2 more songs to split.",
            "Splitting Song B into stems.", "Song B is split. The stems are ready. 1 more song to split."], _said);
    }

    [Fact]
    public void A_song_another_was_put_before_says_that_it_goes_on()
    {
        Tell("A", SplitState.Splitting);
        Tell("B", SplitState.Splitting);
        Tell("B", SplitState.Done, 20, left: 1);
        Tell("A", SplitState.Splitting, 3);
        Assert.Equal("Splitting Song A into stems.", _said[^1]);
        Assert.Equal(4, _said.Count);
    }

    [Fact]
    public void A_failure_is_said_with_its_reason_unless_the_alert_bar_says_it()
    {
        Tell("A", SplitState.Splitting);
        Tell("A", SplitState.Failed, error: "The disk is full.");
        Assert.Equal("Song A could not be split. The disk is full.", _said[^1]);

        Tell("A", SplitState.Splitting);
        _alert = "The disk is full.";
        Tell("A", SplitState.Failed, error: "The disk is full.");
        Assert.Equal("Splitting Song A into stems.", _said[^1]);
    }

    [Fact]
    public void A_cancelled_split_is_said_but_not_a_waiting_song_taken_back()
    {
        Tell("A", SplitState.Splitting);
        Tell("B", SplitState.Queued);
        Tell("B", SplitState.None);
        _splits.Apply(new SplitNews("A", null, SplitState.None)); // deleted: the name is gone from the library
        Assert.Equal(["Splitting Song A into stems.", "Splitting Song A was cancelled."], _said);
    }

    [Fact]
    public void A_song_that_was_split_already_says_nothing()
    {
        Tell("A", SplitState.Done, 20);
        Assert.Empty(_said);
    }

    [Fact]
    public void The_same_words_twice_are_a_change_both_times()
    {
        for (int i = 0; i < 3; i++)
        {
            Tell("A", SplitState.Splitting);
            _alert = "x";
            Tell("A", SplitState.Failed, error: "x"); // the alert bar's
        }
        Assert.Equal(3, _said.Count);
        Assert.All(_said, s => Assert.Equal("Splitting Song A into stems.", s.Trim()));
    }
}
