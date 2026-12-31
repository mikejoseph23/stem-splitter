using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using StemSplitter.Core.LocalApi;
using SongIds = StemSplitter.Core.Library.SongIds;
using StemSplitter.Core.Platform;

namespace StemSplitter.Hosting.Api;

/// <summary>One client from connecting to closing: the caller check, the preface, <c>hello</c>, then calls and progress.</summary>
internal sealed class ApiConnection
{
    /// <summary>Answers and messages the client hasn't read yet. A client that stops reading is cut off here, long before memory matters.</summary>
    private const int MaxUnreadBytes = 1 << 20;

    /// <summary>How long a closing connection waits for the client to take the last answer. Not part of the contract.</summary>
    private static readonly TimeSpan LastWords = TimeSpan.FromMilliseconds(500);

    private readonly ILocalApiConnection _link;
    private readonly ISongSplitter _songs;
    private readonly ApprovalDesk _approvals;
    private readonly string _version;
    private readonly TimeProvider _time;
    private readonly ILogger _log;
    private readonly int _number; // for the log
    private readonly CancellationTokenSource _closed = new();
    private readonly CancellationToken _closing;
    private readonly ITimer _helloTimer;
    private readonly Channel<(byte[] Bytes, bool IsAnswer)> _outbox = Channel.CreateUnbounded<(byte[], bool)>(new() { SingleReader = true });
    private readonly object _gate = new();
    private readonly Dictionary<string, SongFeed> _feeds = new(StringComparer.Ordinal);
    private int _waiting;
    private int _unread;
    private bool _isClosed; // under the lock
    private volatile bool _greeted;

    public ApiConnection(ILocalApiConnection link, ISongSplitter songs, ApprovalDesk approvals, string version, TimeProvider time, ILogger log, int number)
    {
        _link = link;
        _songs = songs;
        _approvals = approvals;
        _version = version;
        _time = time;
        _log = log;
        _number = number;
        _closing = _closed.Token;
        _helloTimer = time.CreateTimer(_ => { if (!_greeted) Close("no hello in time"); }, null, ApiProtocol.HelloLimit, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Who is calling, once the check has passed.</summary>
    public ApiCaller? Caller { get; private set; }

    /// <summary>Closes the connection at once. Safe from any thread and more than once; the first <paramref name="step"/> is logged.</summary>
    public void Close(string step = "this app closed it")
    {
        lock (_gate)
        {
            if (_isClosed) return;
            _isClosed = true;
            foreach (var feed in _feeds.Values) feed.Timer?.Dispose();
            _feeds.Clear();
        }
        _log.LogInformation("Local API {Connection}: closed, {Step}", _number, step);
        _closed.Cancel(); // outside the lock: it runs other code
        _helloTimer.Dispose();
        _outbox.Writer.TryComplete();
        _link.Dispose();
    }

    public async Task RunAsync()
    {
        string step = "the caller has gone";
        try
        {
            // Nothing is read, and nothing is ever written, before this has passed.
            var verdict = _link.Identify();
            if (verdict.Caller is not { } caller)
            {
                _log.LogInformation("Local API {Connection}: caller refused, {Step}", _number, verdict.Refusal);
                step = "refused";
                return;
            }
            _log.LogInformation("Local API {Connection}: accepted from {Caller}", _number, caller.Id);
            var reader = new ApiReader(_link.Stream);
            if (!await reader.ReadPrefaceAsync(_closing).ConfigureAwait(false)) { step = "no preface"; return; }
            Caller = caller;

            var writing = WriteAsync();
            while (await reader.ReadLineAsync(_closing).ConfigureAwait(false) is { } line)
                if (!Take(ApiMessage.Read(line))) { step = "a message outside the contract"; break; }

            // Let the last answer out before closing. The client may still be sending; reading that away keeps the system
            // from throwing the answer away with it.
            _outbox.Writer.TryComplete();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(_closing);
            limit.CancelAfter(LastWords);
            await writing.WaitAsync(limit.Token).ConfigureAwait(false);
            if (_spoke)
            {
                var rest = new byte[4096];
                while (await _link.Stream.ReadAsync(rest, limit.Token).ConfigureAwait(false) > 0) { }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The client is gone, or the connection was closed under the read.
        }
        finally { Close(step); }
    }

    private bool _spoke; // the last message was answered with an error that closes the connection

    /// <summary>Handles one message. False closes the connection.</summary>
    private bool Take(ApiMessage message)
    {
        if (message.IsBatch) return false;
        if (message.Problem is { } problem)
        {
            _spoke = true;
            Send(ApiWriter.Error(null, problem), isAnswer: false);
            return false;
        }
        if (!_greeted && (message.Method != "hello" || message.Id is null)) return false;
        if (message.Id is not { } id) return true; // a notification: ignored

        lock (_gate)
            if (++_waiting > ApiProtocol.MaxWaitingCalls) return false;

        switch (message.Method)
        {
            case "hello": Send(Hello(id, message), isAnswer: true); break; // here, not later: the next line may already be a call
            case "approve": Answer(id, message, ApproveAsync); break;
            case "status": Answer(id, message, StatusAsync); break;
            case "split": Answer(id, message, (i, m) => SongAsync(i, m, _songs.RequestAsync)); break;
            case "cancel": Answer(id, message, (i, m) => SongAsync(i, m, _songs.CancelAsync)); break;
            default: Send(ApiWriter.Error(id, ApiError.UnknownMethod), isAnswer: true); break;
        }
        return true;
    }

    private void Answer(string id, ApiMessage message, Func<string, ApiMessage, Task<byte[]?>> call) => _ = Task.Run(async () =>
    {
        byte[]? answer;
        try
        {
            answer = await call(id, message).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested) { return; }
        catch (ApiRefusedException ex)
        {
            var error = ApiError.Of(ex.Reason);
            _log.LogInformation(ex.InnerException, "Local API {Connection}: {Method} refused, {Code}", _number, message.Method, error.Reason);
            answer = ApiWriter.Error(id, error);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Local API {Connection}: {Method} failed", _number, message.Method);
            answer = ApiWriter.Error(id, ApiError.Of(ApiReason.Internal));
        }
        if (answer is not null) Send(answer, isAnswer: true);
    });

    // ------------------------------------------------------------------------------------------ the calls

    private byte[] Hello(string id, ApiMessage message)
    {
        if (message.WholeNumber("api") is not { } api) return ApiWriter.Error(id, ApiError.InvalidParams);
        if (api < ApiProtocol.MinApi) _log.LogInformation("Local API {Connection}: hello refused, api {Api}", _number, api);
        if (api < ApiProtocol.MinApi) return ApiWriter.Error(id, ApiError.Of(ApiReason.ApiTooOld));
        var approval = _approvals.StateOf(Caller!);
        _log.LogInformation("Local API {Connection}: hello from version {ClientVersion} (api {Api}) answered {State}",
            _number, ForLog(message.Text("version")), api, ApiProtocol.Word(approval));
        _greeted = true;
        _helloTimer.Dispose();
        return ApiWriter.Result(id, w =>
        {
            w.WriteNumber("api", ApiProtocol.Api);
            w.WriteNumber("min_api", ApiProtocol.MinApi);
            w.WriteString("version", _version);
            w.WriteNumber("library_format", ApiProtocol.LibraryFormat);
            w.WriteString("approval", ApiProtocol.Word(approval));
        });
    }

    private async Task<byte[]?> ApproveAsync(string id, ApiMessage message)
    {
        _log.LogInformation("Local API {Connection}: approve", _number);
        var state = await _approvals.AskAsync(Caller!, _closing).ConfigureAwait(false);
        _log.LogInformation("Local API {Connection}: approve answered {State}", _number, ApiProtocol.Word(state));
        return ApiWriter.Result(id, w => w.WriteString("approval", ApiProtocol.Word(state)));
    }

    private async Task<byte[]?> StatusAsync(string id, ApiMessage message)
    {
        RequireApproval();
        var (notReady, queue) = await InTime(_ => Task.FromResult((_songs.NotReady, _songs.QueueOf(Caller!.Key)))).ConfigureAwait(false);
        var problem = notReady is null ? null : await ErrorOf(notReady.Value).ConfigureAwait(false);
        _log.LogInformation("Local API {Connection}: status answered {State}, {Queue} in the queue", _number, problem?.Reason ?? "ready", queue.Count);
        return ApiWriter.Result(id, w =>
        {
            w.WriteBoolean("ready", problem is null);
            if (problem is not null)
            {
                w.WriteString("reason", problem.Reason);
                w.WriteString("message", problem.Message);
                if (problem.Why is not null) w.WriteString("why", problem.Why);
            }
            w.WriteStartArray("queue");
            foreach (var song in queue.Take(ApiProtocol.MaxQueueListed))
            {
                w.WriteStartObject();
                ApiWriter.Song(w, song);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        });
    }

    /// <summary><c>split</c> and <c>cancel</c>: a song id in, the song's state out.</summary>
    private async Task<byte[]?> SongAsync(string id, ApiMessage message, Func<string, string, CancellationToken, Task<SongProgress>> call)
    {
        RequireApproval();
        var song = message.Text("song");
        if (!SongIds.IsSong(song))
        {
            _log.LogInformation("Local API {Connection}: {Method} refused, not a song id", _number, message.Method);
            return ApiWriter.Error(id, ApiError.InvalidParams);
        }
        _log.LogInformation("Local API {Connection}: {Method} {Song}", _number, message.Method, song);

        // Progress for this song waits until the answer is out, so the client never hears of a split before its answer.
        lock (_gate) Feed(song!).Holds++;
        try
        {
            var state = await InTime(ct => call(Caller!.Key, song!, ct)).ConfigureAwait(false);
            _log.LogInformation("Local API {Connection}: {Method} {Song} answered {State}", _number, message.Method, song, ApiProtocol.Word(state.State));
            Send(ApiWriter.Result(id, w => ApiWriter.Song(w, state)), isAnswer: true);
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !_closing.IsCancellationRequested)
        {
            var reason = (ex as ApiRefusedException)?.Reason ?? ApiReason.Internal;
            if (reason == ApiReason.Internal) _log.LogError(ex, "Local API {Connection}: {Method} {Song} failed", _number, message.Method, song);
            else _log.LogInformation(ex.InnerException, "Local API {Connection}: {Method} {Song} refused, {Code}", _number, message.Method, song, ApiError.Of(reason).Reason);
            Send(ApiWriter.Error(id, await ErrorOf(reason).ConfigureAwait(false)), isAnswer: true);
            return null;
        }
        finally { Release(song!); }
    }

    /// <summary>The error for a reason. For <c>sharing_off</c> it also says why, as things are at this moment.</summary>
    private async Task<ApiError> ErrorOf(ApiReason reason)
    {
        var error = ApiError.Of(reason);
        if (reason != ApiReason.SharingOff) return error;
        try { return error with { Why = await InTime(_ => Task.FromResult(_songs.WhySharingIsOff())).ConfigureAwait(false) }; }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Why sharing is off could not be found out");
            return error with { Why = "off" };
        }
    }

    private void RequireApproval()
    {
        if (_approvals.StateOf(Caller!) != ApprovalState.Allowed) throw new ApiRefusedException(ApiReason.NotApproved);
    }

    /// <summary>
    /// Runs a call to the library within the contract's limit. The token ends with the limit, not with the connection:
    /// a client that sends <c>split</c> and goes away has still asked.
    /// </summary>
    private async Task<T> InTime<T>(Func<CancellationToken, Task<T>> call)
    {
        using var limit = new CancellationTokenSource(ApiProtocol.CallLimit, _time);
        var work = Task.Run(() => call(limit.Token));
        try
        {
            return await work.WaitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (limit.IsCancellationRequested)
        {
            _ = work.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            throw new ApiRefusedException(ApiReason.Internal, ex);
        }
    }

    // ------------------------------------------------------------------------------------------ progress

    /// <summary>What this connection has been told about one song.</summary>
    private sealed class SongFeed
    {
        public int Holds;                          // calls about this song that aren't answered yet
        public List<SongProgress> Held { get; } = new();
        public SongState? LastState;
        public long LastSent;
        public SongProgress? Pending;              // the newest count, waiting for its half second
        public ITimer? Timer;
    }

    private SongFeed Feed(string song) => _feeds.TryGetValue(song, out var feed) ? feed : _feeds[song] = new SongFeed();

    /// <summary>Tells the client about a song it asked for: a change of state at once, counts at most twice a second.</summary>
    public void Report(SongProgress progress)
    {
        if (!_greeted) return;
        lock (_gate)
        {
            if (_isClosed) return;
            var feed = Feed(progress.Song);
            if (feed.Holds == 0) Pass(feed, progress);
            else if (feed.Held.Count > 0 && feed.Held[^1].State == progress.State) feed.Held[^1] = progress;
            else feed.Held.Add(progress);
        }
    }

    private void Release(string song)
    {
        lock (_gate)
        {
            if (!_feeds.TryGetValue(song, out var feed) || --feed.Holds > 0) return;
            var held = feed.Held.ToArray();
            feed.Held.Clear();
            foreach (var progress in held) Pass(feed, progress);
            if (feed.Holds == 0 && feed.LastState is null) _feeds.Remove(song);
        }
    }

    private void Pass(SongFeed feed, SongProgress progress) // under the lock
    {
        if (progress.State != feed.LastState || _time.GetElapsedTime(feed.LastSent) >= ApiProtocol.ProgressInterval)
        {
            feed.Timer?.Dispose();
            feed.Timer = null;
            feed.Pending = null;
            feed.LastState = progress.State;
            feed.LastSent = _time.GetTimestamp();
            if (progress.State is SongState.Done or SongState.Stopped or SongState.Failed)
            {
                // The end of this request. A call in flight keeps the feed, and what follows starts afresh.
                feed.LastState = null;
                if (feed.Holds == 0) _feeds.Remove(progress.Song);
            }
            if (_approvals.StateOf(Caller!) == ApprovalState.Allowed) Send(ApiWriter.Progress(progress), isAnswer: false);
            return;
        }
        feed.Pending = progress;
        feed.Timer ??= _time.CreateTimer(_ => SendPending(feed), null, ApiProtocol.ProgressInterval - _time.GetElapsedTime(feed.LastSent), Timeout.InfiniteTimeSpan);
    }

    private void SendPending(SongFeed feed)
    {
        lock (_gate)
        {
            if (_isClosed || feed.Pending is not { } progress) return;
            feed.Timer?.Dispose();
            feed.Timer = null;
            feed.Pending = null;
            feed.LastSent = _time.GetTimestamp();
            if (_approvals.StateOf(Caller!) == ApprovalState.Allowed) Send(ApiWriter.Progress(progress), isAnswer: false);
        }
    }

    // ------------------------------------------------------------------------------------------ writing

    private void Send(byte[] line, bool isAnswer)
    {
        if (Interlocked.Add(ref _unread, line.Length) > MaxUnreadBytes)
        {
            Close("the caller stopped reading");
            return;
        }
        _outbox.Writer.TryWrite((line, isAnswer));
    }

    private async Task WriteAsync()
    {
        try
        {
            await foreach (var (bytes, isAnswer) in _outbox.Reader.ReadAllAsync(_closing).ConfigureAwait(false))
            {
                await _link.Stream.WriteAsync(bytes, _closing).ConfigureAwait(false);
                await _link.Stream.FlushAsync(_closing).ConfigureAwait(false);
                Interlocked.Add(ref _unread, -bytes.Length);
                if (isAnswer) lock (_gate) _waiting--;
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException)
        {
            Close("the caller has gone");
        }
    }

    /// <summary>The client's own words, short and on one line. They go to the log and nowhere else.</summary>
    private static string ForLog(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "?";
        var s = new StringBuilder();
        foreach (var c in text.AsSpan(0, Math.Min(text.Length, 40))) s.Append(char.IsLetterOrDigit(c) || c is ' ' or '.' or '-' or '+' or '_' ? c : '?');
        return s.ToString();
    }
}
