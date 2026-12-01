using System.Text.Json;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using StemSplitter.Core.Commands;

namespace StemSplitter.Cli.Mcp;

/// <summary>
/// An MCP server whose tools are the command catalog, run through an <see cref="ICommandBus"/> (the CLI's routing bus, so
/// a Remote tool with no running host answers with the sentence that says to open the app or run
/// <c>stem-splitter host</c>). The tool list is read from the bus's catalog on every request: nothing is registered by
/// hand and nothing is cached, so a command added to the catalog shows up as a tool.
/// </summary>
internal sealed class McpCommandServer
{
    private static readonly JsonSerializerOptions Pretty = new(CommandJson.Options) { WriteIndented = true };

    private readonly ICommandBus _bus;
    private readonly string _currentDirectory;
    private readonly ILoggerFactory _loggers;
    private readonly ILogger _log;

    /// <summary>Builds the server.</summary>
    /// <param name="bus">Runs the commands.</param>
    /// <param name="currentDirectory">What a relative path argument is relative to.</param>
    /// <param name="loggers">Where the server's own log lines go; never stdout.</param>
    public McpCommandServer(ICommandBus bus, string currentDirectory, ILoggerFactory loggers)
    {
        _bus = bus;
        _currentDirectory = currentDirectory;
        _loggers = loggers;
        _log = loggers.CreateLogger<McpCommandServer>();
    }

    /// <summary>Serves one client over <paramref name="transport"/> until it disconnects or <paramref name="ct"/> is cancelled.</summary>
    public async Task RunAsync(ITransport transport, CancellationToken ct)
    {
        var options = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "stem-splitter", Version = typeof(McpCommandServer).Assembly.GetName().Version?.ToString(3) ?? "0" },
            ServerInstructions = "Split music into stems and control the Stem Splitter player. Tools that act on the player (status, load, play, stem_mute and so on) need the Stem Splitter app, or `stem-splitter host`, to be running.",
            Capabilities = new ServerCapabilities { Tools = new ToolsCapability() },
            Handlers = new McpServerHandlers
            {
                ListToolsHandler = (_, _) => ValueTask.FromResult(new ListToolsResult { Tools = _bus.Catalog.Select(McpToolBuilder.ToTool).ToList() }),
                CallToolHandler = CallAsync,
            },
        };

        await using var server = McpServer.Create(transport, options, _loggers);
        _log.LogInformation("MCP server started with {Count} tools", _bus.Catalog.Count);
        try { await server.RunAsync(ct).ConfigureAwait(false); }
        finally { _log.LogInformation("MCP server stopped"); }
    }

    private async ValueTask<CallToolResult> CallAsync(RequestContext<CallToolRequestParams> request, CancellationToken ct)
    {
        string toolName = request.Params?.Name ?? "";
        var spec = McpToolBuilder.Find(_bus.Catalog, toolName);
        if (spec is null)
            return Failure($"There is no tool named \"{toolName}\". List the tools to see what is available.");

        JsonElement args;
        try { args = McpToolBuilder.BindArguments(spec, request.Params?.Arguments, _currentDirectory); }
        catch (McpArgumentException ex) { return Failure(ex.Message); }

        await using var relay = new ProgressRelay(request.Server, request.Params?.ProgressToken, _log);
        JsonElement result;
        try
        {
            result = await _bus.ExecuteAsync(spec.Name, args, relay, ct).ConfigureAwait(false);
            await relay.DrainAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw; // the client gave up: the SDK answers (or not) as the protocol says
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "{Tool} failed", toolName);
            return Failure(ex.Message);
        }

        if (CommandJson.ErrorOf(result) is { } error) return Failure(error);
        return new CallToolResult { Content = [new TextContentBlock { Text = JsonSerializer.Serialize(result, Pretty) }] };
    }

    private static CallToolResult Failure(string message) =>
        new() { IsError = true, Content = [new TextContentBlock { Text = message }] };

    /// <summary>
    /// Sends a command's progress to the client as MCP progress notifications, in order, and only when the client asked
    /// for them (a progress token on the request). A notification that cannot be sent never fails the command.
    /// </summary>
    private sealed class ProgressRelay : IProgress<CommandProgress>, IAsyncDisposable
    {
        private readonly McpServer _server;
        private readonly ProgressToken? _token;
        private readonly ILogger _log;
        private readonly object _gate = new();
        private Task _tail = Task.CompletedTask;
        private float _last;

        public ProgressRelay(McpServer server, ProgressToken? token, ILogger log)
        {
            _server = server;
            _token = token;
            _log = log;
        }

        public void Report(CommandProgress value)
        {
            if (_token is not { } token) return;
            lock (_gate)
            {
                // The protocol wants progress to increase with every notification, whether or not a fraction is known.
                float progress = Math.Max(_last + 0.0001f, (float)(value.Fraction ?? 0));
                _last = progress;
                var note = new ProgressNotificationValue { Progress = progress, Message = value.Message, Total = value.Fraction is null ? null : 1f };
                _tail = _tail.ContinueWith(
                    async _ =>
                    {
                        try { await _server.NotifyProgressAsync(token, note).ConfigureAwait(false); }
                        catch (Exception ex) { _log.LogDebug(ex, "progress notification not sent"); }
                    },
                    TaskScheduler.Default).Unwrap();
            }
        }

        /// <summary>Waits until every notification reported so far has been sent, so they reach the client before the result does.</summary>
        public Task DrainAsync()
        {
            lock (_gate) return _tail;
        }

        public async ValueTask DisposeAsync() => await DrainAsync().ConfigureAwait(false);
    }
}
