using System.Text.Json;
using StemSplitter.Core.Commands;

namespace StemSplitter.Hosting.Control;

/// <summary>
/// The bus the CLI uses. A <see cref="CommandScope.Remote"/> command needs a running app or host and otherwise fails
/// with <see cref="CommandCatalog.NoHostSentence"/>. A <see cref="CommandScope.Batch"/> command goes to the running host
/// when there is one (so only one model is in memory) and runs in-process when there is not. The connection and the
/// in-process bus are made the first time they are needed, so a command that needs neither (an unknown name) costs nothing.
/// </summary>
public sealed class RoutingCommandBus : ICommandBus, IAsyncDisposable
{
    private readonly Func<CancellationToken, Task<ICommandBus?>> _connect;
    private readonly Func<CancellationToken, Task<ICommandBus>> _local;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _connected;
    private ICommandBus? _remote;
    private ICommandBus? _localBus;

    /// <summary>Builds the router.</summary>
    /// <param name="connect">Connects to a running host, or returns null when there is none.</param>
    /// <param name="local">Builds the in-process bus (and whatever it needs) the first time a batch command needs it.</param>
    public RoutingCommandBus(Func<CancellationToken, Task<ICommandBus?>> connect, Func<CancellationToken, Task<ICommandBus>> local)
    {
        _connect = connect;
        _local = local;
    }

    /// <summary>Connects through the control socket at <paramref name="endpoint"/>.</summary>
    public static Func<CancellationToken, Task<ICommandBus?>> ConnectorFor(string endpoint) =>
        async ct => await RemoteCommandBus.TryConnectAsync(endpoint, ct).ConfigureAwait(false);

    /// <inheritdoc />
    public IReadOnlyList<CommandSpec> Catalog => CommandCatalog.All;

    /// <summary>True when the last command went to a running host.</summary>
    public bool UsedRemote { get; private set; }

    /// <inheritdoc />
    public async Task<JsonElement> ExecuteAsync(string name, JsonElement args, IProgress<CommandProgress>? progress, CancellationToken ct)
    {
        var spec = CommandCatalog.Find(name);
        if (spec is null)
            return CommandJson.Error($"There is no command named \"{name}\". Run `stem-splitter --help` to see the commands.");

        var remote = await RemoteAsync(ct).ConfigureAwait(false);
        if (remote is not null)
        {
            UsedRemote = true;
            return await remote.ExecuteAsync(name, args, progress, ct).ConfigureAwait(false);
        }
        UsedRemote = false;
        if (spec.Scope == CommandScope.Remote) return CommandJson.Error(CommandCatalog.NoHostSentence);

        var local = await LocalAsync(ct).ConfigureAwait(false);
        return await local.ExecuteAsync(name, args, progress, ct).ConfigureAwait(false);
    }

    private async Task<ICommandBus?> RemoteAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_connected)
            {
                _remote = await _connect(ct).ConfigureAwait(false);
                _connected = true;
            }
            return _remote;
        }
        finally { _gate.Release(); }
    }

    private async Task<ICommandBus> LocalAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { return _localBus ??= await _local(ct).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    /// <summary>Closes the connection and whatever the in-process bus owns.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_remote is IAsyncDisposable remote) await remote.DisposeAsync().ConfigureAwait(false);
        if (_localBus is IAsyncDisposable local) await local.DisposeAsync().ConfigureAwait(false);
        _gate.Dispose();
    }
}
