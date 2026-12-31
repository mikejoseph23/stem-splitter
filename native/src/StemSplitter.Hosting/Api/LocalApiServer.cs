using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.LocalApi;
using StemSplitter.Core.Localization;
using StemSplitter.Core.Platform;

namespace StemSplitter.Hosting.Api;

/// <summary>
/// The local API of <c>docs/local-api.md</c>: how Play Music Online asks this app to split a song. It has its own transport,
/// its own five calls and its own small view of the library (<see cref="ISongSplitter"/>). Nothing is passed on to the
/// command catalog, and the channel the command line uses (<see cref="Control.ControlServer"/>) knows nothing of it.
/// </summary>
/// <remarks>
/// The loop over <c>System.Text.Json</c> is written by hand. StreamJsonRpc, which the command channel uses, has no limit
/// on a line's length or on waiting calls and answers a batch or a broken line its own way; the contract fixes all of these.
/// </remarks>
public sealed class LocalApiServer : IAsyncDisposable
{
    private readonly ILocalApiTransport _transport;
    private readonly ISongSplitter _songs;
    private readonly ApprovalDesk _approvals;
    private readonly TimeProvider _time;
    private readonly ILogger _log;
    private readonly string _version;
    private readonly object _gate = new();
    private readonly Dictionary<ApiConnection, Task> _connections = new();
    private readonly CancellationTokenSource _stop = new();
    private ILocalApiListener? _listener;
    private Task _accepting = Task.CompletedTask;
    private bool _disposed;
    private int _numbers; // under the lock

    /// <summary>Builds the server. Nothing listens until <see cref="Start"/>.</summary>
    public LocalApiServer(ILocalApiTransport transport, ISongSplitter songs, ApprovalDesk approvals, string version,
        TimeProvider? time = null, ILogger<LocalApiServer>? logger = null)
    {
        _transport = transport;
        _songs = songs;
        _approvals = approvals;
        _version = version;
        _time = time ?? TimeProvider.System;
        _log = logger ?? NullLogger<LocalApiServer>.Instance;
    }

    /// <summary>Whether it is listening, and if not, why (one sentence).</summary>
    public Capability Status { get; private set; } = Capability.No(CoreText.Get("Api.NotStarted"));

    /// <summary>Clients connected right now.</summary>
    internal int ConnectionCount
    {
        get { lock (_gate) return _connections.Count; }
    }

    /// <summary>Starts listening. Never throws: an app without its local API still works, and <see cref="Status"/> says why.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _listener is not null) return;
            if (!_transport.Availability.Supported)
            {
                Status = _transport.Availability;
                _log.LogInformation("The local API is not available here");
                return;
            }
            try
            {
                _listener = _transport.Listen(_version);
            }
            catch (Exception ex)
            {
                Status = Capability.No(CoreText.Get("Api.CouldNotStart"));
                _log.LogWarning(ex, "The local API could not start; the app carries on without it");
                return;
            }
            Status = Capability.Yes;
            _songs.Progress += OnProgress;
            var listener = _listener;
            _accepting = Task.Run(() => AcceptAsync(listener));
        }
        _log.LogInformation("The local API is listening");
    }

    /// <summary>Somebody looks for the API (<c>stem-splitter://start</c>): makes sure that it can be found. Never throws.</summary>
    public void Announce()
    {
        ILocalApiListener? listener;
        lock (_gate) listener = _listener;
        try { listener?.Announce(); }
        catch (Exception ex) { _log.LogWarning(ex, "The local API's endpoint could not be written"); }
    }

    private async Task AcceptAsync(ILocalApiListener listener)
    {
        while (!_stop.IsCancellationRequested)
        {
            ILocalApiConnection link;
            try
            {
                link = await listener.AcceptAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception) when (_stop.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Accepting a local API connection failed");
                await Task.Delay(100, CancellationToken.None).ConfigureAwait(false);
                continue;
            }
            lock (_gate)
            {
                if (_disposed || _connections.Count >= ApiProtocol.MaxConnections)
                {
                    _log.LogInformation("Local API: a connection was refused; {Count} are open, or the app is closing", _connections.Count);
                    link.Dispose();
                    continue;
                }
                var connection = new ApiConnection(link, _songs, _approvals, _version, _time, _log, ++_numbers);
                // The run starts on another thread and removes itself under this lock, so it can't finish before it is listed.
                _connections[connection] = Task.Run(async () =>
                {
                    try { await connection.RunAsync().ConfigureAwait(false); }
                    catch (Exception ex) { _log.LogError(ex, "A local API connection failed"); }
                    finally
                    {
                        connection.Close();
                        lock (_gate) _connections.Remove(connection);
                    }
                });
            }
        }
    }

    private void OnProgress(string asker, SongProgress progress)
    {
        List<ApiConnection> targets;
        lock (_gate) targets = _connections.Keys.Where(c => c.Caller?.Key == asker).ToList();
        foreach (var connection in targets) connection.Report(progress);
    }

    /// <summary>Stops listening, takes the endpoint back and closes every connection. Splits that were asked for go on.</summary>
    public async ValueTask DisposeAsync()
    {
        ILocalApiListener? listener;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            listener = _listener;
            _listener = null;
            Status = Capability.No(CoreText.Get("Api.NotStarted"));
        }
        _stop.Cancel();
        if (listener is not null)
        {
            _songs.Progress -= OnProgress;
            try { listener.Dispose(); }
            catch (Exception ex) { _log.LogWarning(ex, "The local API did not stop cleanly"); }
        }
        await _accepting.ConfigureAwait(false);
        KeyValuePair<ApiConnection, Task>[] open;
        lock (_gate) open = _connections.ToArray();
        foreach (var (connection, _) in open) connection.Close();
        await Task.WhenAll(open.Select(c => c.Value)).ConfigureAwait(false);
        _stop.Dispose();
    }
}
