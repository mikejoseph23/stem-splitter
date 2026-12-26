using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StemSplitter.Core.LocalApi;
using StemSplitter.ViewModels.Localization;

namespace StemSplitter.ViewModels;

/// <summary>
/// The question whether another app may split songs with Stem Splitter: Allow, Don't allow, or closed without an answer.
/// The window can appear while the person types or clicks in the other app, so nothing counts in its first moment.
/// </summary>
public sealed partial class ApprovalViewModel : ObservableObject
{
    /// <summary>How long after it appears the window ignores every key and click.</summary>
    public static readonly TimeSpan Deaf = TimeSpan.FromMilliseconds(500);

    private readonly TaskCompletionSource<ApprovalAnswer> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TimeProvider _time;
    private long? _appeared;

    /// <param name="appName">The app's name from our own list, never from its message.</param>
    /// <param name="movesTo">Allow also turns sharing on: the folder the songs move to. Null when it only allows.</param>
    /// <param name="time">The clock (tests).</param>
    public ApprovalViewModel(string appName, string? movesTo = null, TimeProvider? time = null)
    {
        MovesText = movesTo is null ? null : UiText.Format("Approval.Moves", SharingViewModel.ShortPath(movesTo, Core.Platform.PlatformWording.Current));
        _time = time ?? TimeProvider.System;
        Question = UiText.Format("Approval.Question", appName);
    }

    /// <summary>"Allow Play Music Online to split songs with Stem Splitter?"</summary>
    public string Question { get; }

    /// <summary>"Your split songs and live sessions then move to …", or null when sharing is on or can't be turned on.</summary>
    public string? MovesText { get; }

    /// <summary>"The move can't be undone, and Stem Splitter restarts for it. …"</summary>
    public string MovesOnceText { get; } = UiText.Get("Approval.MovesOnce");

    /// <summary>Allow only allows, which can be changed later.</summary>
    public bool OnlyAllows => MovesText is null;

    /// <summary>Completes with the first answer.</summary>
    public Task<ApprovalAnswer> Answer => _answer.Task;

    /// <summary>The window is on screen: the first moment begins.</summary>
    public void Appeared() => _appeared ??= _time.GetTimestamp();

    /// <summary>The first moment is over, so input is meant for this window.</summary>
    public bool Listens => _appeared is { } at && _time.GetElapsedTime(at) >= Deaf;

    /// <summary>Allows the app.</summary>
    [RelayCommand]
    private void Allow() => Give(ApprovalAnswer.Allow);

    /// <summary>Refuses the app.</summary>
    [RelayCommand]
    private void DontAllow() => Give(ApprovalAnswer.DontAllow);

    /// <summary>Esc or the close button: no answer. False in the first moment, when the window stays.</summary>
    public bool Dismiss() => Give(ApprovalAnswer.NoAnswer);

    /// <summary>The question is over without the person (nobody waits any more, or the app quits).</summary>
    public void Withdraw() => _answer.TrySetResult(ApprovalAnswer.NoAnswer);

    private bool Give(ApprovalAnswer answer)
    {
        if (!Listens) return false;
        _answer.TrySetResult(answer);
        return true;
    }
}
