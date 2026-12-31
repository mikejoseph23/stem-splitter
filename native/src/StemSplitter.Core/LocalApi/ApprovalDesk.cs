using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Library;
using StemSplitter.Core.Settings;

namespace StemSplitter.Core.LocalApi;

/// <summary>What came of the question.</summary>
public enum ApprovalAnswer
{
    /// <summary>The user closed it without choosing.</summary>
    NoAnswer,

    /// <summary>Allow.</summary>
    Allow,

    /// <summary>Don't allow.</summary>
    DontAllow,

    /// <summary>This build can't ask. The client is told no, and nothing is stored, because the user said nothing.</summary>
    CannotAsk,
}

/// <summary>
/// Shows "Allow {app} to split songs with Stem Splitter?" and returns what the user chose. Called for one question at a
/// time, on a background thread. The token is cancelled when the question must close: after 60 seconds, or when nobody is
/// waiting for the answer any more.
/// </summary>
public interface IApprovalPrompt
{
    /// <summary>
    /// Asks about <paramref name="app"/>; show <see cref="ApiCaller.Name"/>. With <paramref name="movesTo"/>, saying yes also
    /// turns sharing on, and the question must say that the songs move to that folder.
    /// </summary>
    Task<ApprovalAnswer> AskAsync(ApiCaller app, string? movesTo, CancellationToken close);
}

/// <summary>The prompt of a build with no question to show: nothing appears and nothing is allowed.</summary>
public sealed class NoApprovalPrompt : IApprovalPrompt
{
    /// <inheritdoc />
    public Task<ApprovalAnswer> AskAsync(ApiCaller app, string? movesTo, CancellationToken close) => Task.FromResult(ApprovalAnswer.CannotAsk);
}

/// <summary>
/// Runs the approval question by the contract's rules: one on screen at a time, a second <c>approve</c> of the same app
/// waits for the same answer, the question closes after 60 seconds, and it closes when the last one waiting goes. While
/// sharing is off, Allow also turns it on, and an app that is allowed already is asked about again.
/// </summary>
public sealed class ApprovalDesk
{
    /// <summary>How long an <c>approve</c> waits for the user.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private readonly ApprovedApps _apps;
    private readonly IApprovalPrompt _prompt;
    private readonly LibrarySharing? _sharing;
    private readonly TimeProvider _time;
    private readonly ILogger _log;
    private readonly object _gate = new();
    private readonly Dictionary<string, Question> _open = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _screen = new(1, 1);

    /// <summary>Builds the desk.</summary>
    public ApprovalDesk(ApprovedApps apps, IApprovalPrompt prompt, TimeProvider? time = null, ILogger<ApprovalDesk>? logger = null, LibrarySharing? sharing = null)
    {
        _sharing = sharing;
        _apps = apps;
        _prompt = prompt;
        _time = time ?? TimeProvider.System;
        _log = logger ?? NullLogger<ApprovalDesk>.Instance;
    }

    private sealed class Question
    {
        public required CancellationTokenSource Close { get; init; }
        public Task<ApprovalState> Answer { get; set; } = Task.FromResult(ApprovalState.Needed);
        public int Waiting { get; set; }
    }

    /// <summary>What the user has said so far. Never asks.</summary>
    public ApprovalState StateOf(ApiCaller caller) => _apps.StateOf(caller);

    /// <summary>A question is on screen, or waits for its turn.</summary>
    public bool IsAsking
    {
        get { lock (_gate) return _open.Count > 0; }
    }

    /// <summary>
    /// Asks the user unless the app is already allowed and sharing needs no yes either. <paramref name="gone"/> is the caller's connection closing; the
    /// question closes with the last caller.
    /// </summary>
    public async Task<ApprovalState> AskAsync(ApiCaller caller, CancellationToken gone)
    {
        gone.ThrowIfCancellationRequested();
        if (_apps.StateOf(caller) == ApprovalState.Allowed && _sharing?.CanTurnOn != true) return ApprovalState.Allowed;

        Question question;
        lock (_gate)
        {
            if (!_open.TryGetValue(caller.Key, out question!))
            {
                // One limit for the question, from when it was first asked: joining it doesn't keep it on screen longer.
                question = new Question { Close = new CancellationTokenSource(Limit, _time) };
                _open[caller.Key] = question;
                var own = question;
                question.Answer = Task.Run(() => RunAsync(caller, own));
            }
            question.Waiting++;
        }
        try
        {
            return await question.Answer.WaitAsync(gone).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                if (--question.Waiting == 0)
                {
                    // Nobody is waiting: an answer given from here on is not one to act on, and the next caller asks afresh.
                    if (_open.TryGetValue(caller.Key, out var now) && ReferenceEquals(now, question)) _open.Remove(caller.Key);
                    question.Close.Cancel();
                }
            }
        }
    }

    /// <summary>No answer changes nothing: an app that was allowed before, and was asked about again because of sharing, still is.</summary>
    private ApprovalState Unanswered(ApiCaller caller) =>
        _apps.StateOf(caller) == ApprovalState.Allowed ? ApprovalState.Allowed : ApprovalState.Needed;

    private async Task<ApprovalState> RunAsync(ApiCaller caller, Question question)
    {
        var close = question.Close.Token;
        bool mine = false;
        try
        {
            await _screen.WaitAsync(close).ConfigureAwait(false);
            mine = true;
            string? movesTo = _sharing?.CanTurnOn == true ? _sharing.Folder : null;
            _log.LogInformation("asking the person about {Caller}; allowing it turns sharing on: {Sharing}", caller.Id, movesTo is not null);
            var answer = await _prompt.AskAsync(caller, movesTo, close).WaitAsync(close).ConfigureAwait(false);
            _log.LogInformation("the person's answer about {Caller}: {Answer}", caller.Id, answer);
            lock (_gate)
            {
                if (_open.TryGetValue(caller.Key, out var now) && ReferenceEquals(now, question)) _open.Remove(caller.Key);
                if (close.IsCancellationRequested) return Unanswered(caller);
                switch (answer)
                {
                    case ApprovalAnswer.Allow:
                        _apps.Answer(caller, true);
                        break; // sharing next, outside the lock
                    case ApprovalAnswer.DontAllow:
                        _apps.Answer(caller, false);
                        return ApprovalState.Denied;
                    case ApprovalAnswer.CannotAsk:
                        return ApprovalState.Denied;
                    default:
                        return Unanswered(caller);
                }
            }
            if (movesTo is not null) _sharing!.TurnOnByAllowing(); // only what the question said
            return ApprovalState.Allowed;
        }
        catch (OperationCanceledException)
        {
            return Unanswered(caller);
        }
        catch (SettingsFileException ex)
        {
            _log.LogWarning(ex, "The answer about {Caller} could not be saved, so it does not count", caller.Id);
            return ApprovalState.Needed;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Asking about {Caller} failed", caller.Id);
            return ApprovalState.Needed;
        }
        finally
        {
            lock (_gate)
                if (_open.TryGetValue(caller.Key, out var now) && ReferenceEquals(now, question)) _open.Remove(caller.Key);
            if (mine) _screen.Release();
        }
    }
}
