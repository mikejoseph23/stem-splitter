using CommunityToolkit.Mvvm.ComponentModel;
using StemSplitter.Core.Jobs;
using StemSplitter.ViewModels.Localization;
using StemSplitter.ViewModels.State;

namespace StemSplitter.ViewModels;

/// <summary>
/// What a screen reader says about songs being split: the start, a quarter now and then, and the end. The window shows the
/// same things in its status display, which is not read out by itself.
/// </summary>
/// <remarks>
/// <c>alertText</c> is what the alert bar says: it is read out itself, so a failure it already gives is not said again here.
/// </remarks>
public sealed partial class SplitAnnouncer(Func<string?> alertText, Func<DateTimeOffset> now) : ObservableObject
{
    /// <summary>The shortest time between anything said and the next quarter, so a quick split is only its start and end.</summary>
    public static readonly TimeSpan QuietTime = TimeSpan.FromSeconds(10);

    private sealed class Song
    {
        public string Title = string.Empty;
        public bool Started;
        public bool Interrupted;
        public int Quarter;
    }

    private readonly Dictionary<string, Song> _songs = new(StringComparer.Ordinal);
    private DateTimeOffset _lastSaid;

    /// <summary>The latest sentence, for a polite live region.</summary>
    [ObservableProperty]
    private string _spoken = string.Empty;

    /// <summary>
    /// <paramref name="text"/> in a form a live region takes as new: the same words as last time get a space at the end,
    /// because a text that doesn't change is not read again.
    /// </summary>
    public static string Again(string? last, string text) => text == last ? text + "\u00A0" : text;

    /// <summary>One piece of news, on the UI thread.</summary>
    public void Apply(SplitNews news)
    {
        _songs.TryGetValue(news.Id, out var song);
        switch (news.State)
        {
            case SplitState.Queued or SplitState.Splitting:
                // A song that waits says nothing yet; it is only remembered, so that its end is told.
                if (song is null) _songs[news.Id] = song = new Song();
                if (news.Title is { Length: > 0 } title) song.Title = title;
                if (news.State == SplitState.Splitting) Progress(song, news);
                return;
            case SplitState.Done:
                if (!End(news.Id)) return; // it was split already when it was opened, or its end has been told
                Say(news.Left > 0
                    ? UiText.Plural("Split.DoneMore", news.Left, song!.Title)
                    : UiText.Format("Split.Done", song!.Title));
                return;
            case SplitState.Failed:
                if (!End(news.Id)) return;
                var why = UiText.Core(news.Error);
                if (alertText() != why) Say(UiText.Format("Split.Failed", song!.Title, why));
                return;
            default: // stopped, or deleted
                if (End(news.Id) && song!.Started) Say(UiText.Format("Split.Cancelled", song.Title));
                return;
        }
    }

    private void Progress(Song song, SplitNews news)
    {
        int quarter = news.Total > 0 ? Math.Min(3, news.Ready * 4 / news.Total) : 0;
        if (!song.Started || song.Interrupted)
        {
            (song.Started, song.Interrupted) = (true, false);
            song.Quarter = quarter;
            Say(UiText.Format("Split.Started", song.Title));
        }
        else if (quarter > song.Quarter && now() - _lastSaid >= QuietTime)
        {
            song.Quarter = quarter;
            Say(UiText.Format("Split.Progress", song.Title, quarter * 25));
        }
    }

    /// <summary>Forgets a song. False when nothing was known of it.</summary>
    private bool End(string id)
    {
        if (!_songs.Remove(id, out var ended)) return false;
        // A song this one was put before goes on now: that is a start again for who listens.
        if (ended.Started) foreach (var other in _songs.Values) other.Interrupted = true;
        return true;
    }

    private void Say(string text)
    {
        _lastSaid = now();
        Spoken = Again(Spoken, text);
    }
}
