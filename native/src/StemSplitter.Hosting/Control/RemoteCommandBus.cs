using System.Text.Json;
using StemSplitter.Core.Commands;
using StreamJsonRpc;
using StemSplitter.Core.Localization;

namespace StemSplitter.Hosting.Control;

/// <summary>
/// A command bus that sends every command to a running app or host over the control socket. A lost connection becomes
/// an error result, like any other failure; a cancelled call cancels the command on the host.
/// </summary>
public sealed class RemoteCommandBus : ICommandBus, IAsyncDisposable
{
    /// <summary>The sentence a command fails with when the host goes away under it.</summary>
    public static string ConnectionLostSentence => CoreText.Get("Control.ConnectionLost");

    private readonly JsonRpc _rpc;

    private RemoteCommandBus(JsonRpc rpc) => _rpc = rpc;

    /// <summary>Raised on a thread-pool thread for each state change the host reports after <see cref="SubscribeAsync"/>.</summary>
    public event Action<JsonElement>? StateChanged;

    private void OnStateChanged(JsonElement state) => StateChanged?.Invoke(state);

    /// <summary>Connects to the host at <paramref name="endpoint"/>, or returns null when none is listening.</summary>
    public static async Task<RemoteCommandBus?> TryConnectAsync(string endpoint, CancellationToken ct = default)
    {
        var stream = await ControlTransport.TryConnectAsync(endpoint, ct).ConfigureAwait(false);
        if (stream is null) return null;
        var rpc = ControlRpc.Create(stream);
        var bus = new RemoteCommandBus(rpc);
        rpc.AddLocalRpcMethod(ControlMethods.StateChanged, new Action<JsonElement>(bus.OnStateChanged));
        rpc.StartListening();
        return bus;
    }

    /// <inheritdoc />
    public IReadOnlyList<CommandSpec> Catalog => CommandCatalog.All;

    /// <summary>True until the connection drops or the bus is disposed.</summary>
    public bool Connected => !_rpc.Completion.IsCompleted;

    /// <inheritdoc />
    public async Task<JsonElement> ExecuteAsync(string name, JsonElement args, IProgress<CommandProgress>? progress, CancellationToken ct)
    {
        try
        {
            var parameters = new object?[] { name, args.ValueKind == JsonValueKind.Undefined ? JsonDocument.Parse("{}").RootElement : args, progress };
            return await _rpc.InvokeWithCancellationAsync<JsonElement>(ControlMethods.Execute, parameters, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (RemoteInvocationException ex)
        {
            return CommandJson.Error(ex.Message);
        }
        catch (Exception ex) when (ex is ConnectionLostException or ObjectDisposedException or IOException or InvalidOperationException)
        {
            return CommandJson.Error(ConnectionLostSentence);
        }
    }

    /// <summary>
    /// Subscribes to player state changes. Returns the current state; <see cref="StateChanged"/> then fires for every
    /// later change (anything but the position).
    /// </summary>
    public async Task<JsonElement> SubscribeAsync(CancellationToken ct = default) =>
        await _rpc.InvokeWithCancellationAsync<JsonElement>(ControlMethods.Subscribe, Array.Empty<object>(), ct).ConfigureAwait(false);

    /// <summary>Closes the connection.</summary>
    public ValueTask DisposeAsync()
    {
        _rpc.Dispose();
        return ValueTask.CompletedTask;
    }
}
