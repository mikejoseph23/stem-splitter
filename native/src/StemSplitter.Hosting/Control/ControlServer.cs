using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StreamJsonRpc;

namespace StemSplitter.Hosting.Control;

/// <summary>
/// Serves the command bus on the control socket: JSON-RPC 2.0, one JSON message per line, two methods
/// (<c>execute</c> and <c>subscribe</c>). The socket file is mode 0600, a live socket at startup means another host is
/// running (this one refuses), and a dead socket file is removed. A client that goes away cancels the commands it started.
/// </summary>
public sealed class ControlServer : IControlStatus, IAsyncDisposable
{
    /// <summary>The longest Unix socket path that is safe on macOS and Linux, in UTF-8 bytes.</summary>
    public const int MaxSocketPathBytes = 100;

    private readonly ICommandBus _bus;
    private readonly Lazy<IPlayer> _player;
    private readonly string _endpoint;
    private readonly ILogger _log;
    private readonly object _gate = new();
    private readonly List<Connection> _connections = new();
    private IControlListener? _listener;
    private CancellationTokenSource? _stop;
    private Task? _acceptLoop;
    private bool _watchingPlayer;

    /// <summary>Builds the server. Nothing is listened on until <see cref="StartAsync"/>.</summary>
    public ControlServer(ICommandBus bus, Lazy<IPlayer> player, IAppPaths paths, ILogger<ControlServer>? logger = null)
        : this(bus, player, paths.ControlEndpoint, logger) { }

    /// <summary>Builds the server on an explicit endpoint (tests).</summary>
    public ControlServer(ICommandBus bus, Lazy<IPlayer> player, string endpoint, ILogger<ControlServer>? logger = null)
    {
        _bus = bus;
        _player = player;
        _endpoint = endpoint;
        _log = logger ?? NullLogger<ControlServer>.Instance;
    }

    /// <inheritdoc />
    public string Endpoint => _endpoint;

    /// <inheritdoc />
    public bool Listening
    {
        get { lock (_gate) return _listener is not null; }
    }

    /// <summary>Number of clients connected right now.</summary>
    public int ClientCount
    {
        get { lock (_gate) return _connections.Count; }
    }

    /// <summary>
    /// Checks that no other host owns the endpoint, without listening, so a second host can refuse before it loads a model.
    /// </summary>
    /// <exception cref="ControlEndpointException">Another host is running at the endpoint.</exception>
    public async Task EnsureFreeAsync(CancellationToken ct = default)
    {
        using var probe = await ControlTransport.TryConnectAsync(_endpoint, ct).ConfigureAwait(false);
        if (probe is not null)
            throw new ControlEndpointException($"Another Stem Splitter is already running and listening at {_endpoint}. Close it, or send commands to it instead.");
    }

    /// <summary>Starts listening.</summary>
    /// <exception cref="ControlEndpointException">Another host is running at the endpoint, or the endpoint cannot be created.</exception>
    public async Task StartAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_listener is not null) return;
        }
        if (!OperatingSystem.IsWindows() && Encoding.UTF8.GetByteCount(_endpoint) > MaxSocketPathBytes)
            throw new ControlEndpointException($"The control socket path is too long for this system ({Encoding.UTF8.GetByteCount(_endpoint)} bytes, the limit is {MaxSocketPathBytes}): {_endpoint}");

        var listener = await ControlTransport.ListenAsync(_endpoint, ct).ConfigureAwait(false);
        var stop = new CancellationTokenSource();
        lock (_gate)
        {
            _listener = listener;
            _stop = stop;
            _acceptLoop = Task.Run(() => AcceptLoopAsync(listener, stop.Token));
        }
        _log.LogInformation("Listening for commands at {Endpoint}", _endpoint);
    }

    private async Task AcceptLoopAsync(IControlListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Stream stream;
            try
            {
                stream = await listener.AcceptAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Accepting a control connection failed");
                await Task.Delay(100, CancellationToken.None).ConfigureAwait(false);
                continue;
            }
            var connection = new Connection(this, stream);
            lock (_gate) _connections.Add(connection);
            connection.Start();
        }
    }

    /// <summary>Stops listening, drops every client and removes the socket file.</summary>
    public async ValueTask DisposeAsync()
    {
        IControlListener? listener;
        CancellationTokenSource? stop;
        Task? loop;
        List<Connection> open;
        lock (_gate)
        {
            listener = _listener;
            stop = _stop;
            loop = _acceptLoop;
            _listener = null;
            _stop = null;
            _acceptLoop = null;
            open = _connections.ToList();
        }
        if (listener is null) return;
        stop!.Cancel();
        listener.Dispose();
        if (loop is not null) await loop.ConfigureAwait(false);
        foreach (var connection in open) await connection.DisposeAsync().ConfigureAwait(false);
        stop.Dispose();
        if (_watchingPlayer && _player.IsValueCreated) _player.Value.Changed -= OnPlayerChanged;
    }

    private void Remove(Connection connection)
    {
        lock (_gate) _connections.Remove(connection);
    }

    private async Task<JsonElement> StartWatchingAsync()
    {
        var player = _player.Value;
        lock (_gate)
        {
            if (!_watchingPlayer)
            {
                _watchingPlayer = true;
                player.Changed += OnPlayerChanged;
            }
        }
        return CommandJson.ToElement(CommandWire.Snapshot(player.Current));
    }

    private void OnPlayerChanged(PlayerSnapshot snapshot)
    {
        List<Connection> targets;
        lock (_gate) targets = _connections.Where(c => c.Subscribed).ToList();
        if (targets.Count == 0) return;
        var wire = CommandJson.ToElement(CommandWire.Snapshot(snapshot));
        foreach (var connection in targets) connection.Notify(ControlMethods.StateChanged, wire);
    }

    /// <summary>One client.</summary>
    private sealed class Connection : IAsyncDisposable
    {
        private readonly ControlServer _server;
        private readonly JsonRpc _rpc;
        private readonly CancellationTokenSource _gone = new();

        public Connection(ControlServer server, Stream stream)
        {
            _server = server;
            _rpc = ControlRpc.Create(stream);
            _rpc.AddLocalRpcTarget(new Target(this), new JsonRpcTargetOptions { DisposeOnDisconnect = false });
        }

        public bool Subscribed { get; private set; }

        public void Start()
        {
            _rpc.StartListening();
            _ = _rpc.Completion.ContinueWith(_ =>
            {
                // Whatever this client started is no use to anyone now.
                try { _gone.Cancel(); } catch (ObjectDisposedException) { }
                _server.Remove(this);
                _rpc.Dispose();
            }, TaskScheduler.Default);
        }

        public void Notify(string method, JsonElement payload)
        {
            _ = _rpc.NotifyAsync(method, new object[] { payload }).ContinueWith(
                t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted); // a client that is gone is not the player's problem
        }

        public ValueTask DisposeAsync()
        {
            try { _gone.Cancel(); } catch (ObjectDisposedException) { }
            _rpc.Dispose();
            return ValueTask.CompletedTask;
        }

        private sealed class Target
        {
            private readonly Connection _owner;

            public Target(Connection owner) => _owner = owner;

            [JsonRpcMethod(ControlMethods.Execute)]
            public async Task<JsonElement> ExecuteAsync(string name, JsonElement args = default, IProgress<CommandProgress>? progress = null, CancellationToken cancellationToken = default)
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _owner._gone.Token);
                return await _owner._server._bus.ExecuteAsync(name, args, progress, linked.Token).ConfigureAwait(false);
            }

            [JsonRpcMethod(ControlMethods.Subscribe)]
            public async Task<JsonElement> SubscribeAsync()
            {
                var current = await _owner._server.StartWatchingAsync().ConfigureAwait(false);
                _owner.Subscribed = true;
                return current;
            }
        }
    }
}
