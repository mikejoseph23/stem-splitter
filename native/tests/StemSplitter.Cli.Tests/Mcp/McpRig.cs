using System.IO.Pipelines;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using StemSplitter.Cli.Mcp;
using StemSplitter.Core.Commands;
using StemSplitter.Hosting;
using StemSplitter.Hosting.Control;

namespace StemSplitter.Cli.Tests.Mcp;

/// <summary>An MCP server over a bus, an in-process client connected to it through two pipes, and a way to stop both.</summary>
internal sealed class McpRig : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _serverRun;
    private readonly AppHost? _app;

    private McpRig(McpClient client, Task serverRun, AppHost? app)
    {
        Client = client;
        _serverRun = serverRun;
        _app = app;
    }

    public McpClient Client { get; }

    /// <summary>The same routing the CLI uses over a host built with fakes on <paramref name="rig"/>'s temp folder, with no running host to connect to.</summary>
    public static Task<McpRig> OverHostAsync(CliTestRig rig)
    {
        var app = AppHost.Create(rig.Host);
        var router = new RoutingCommandBus(_ => Task.FromResult<ICommandBus?>(null), _ => Task.FromResult(app.Commands));
        return StartAsync(router, rig.Temp, app);
    }

    public static async Task<McpRig> StartAsync(ICommandBus bus, string currentDirectory, AppHost? app = null)
    {
        var toServer = new Pipe();
        var toClient = new Pipe();
        var server = new McpCommandServer(bus, currentDirectory, NullLoggerFactory.Instance);
        var transport = new ModelContextProtocol.Server.StreamServerTransport(toServer.Reader.AsStream(), toClient.Writer.AsStream(), "test");
        var cts = new CancellationTokenSource();
        var run = Task.Run(async () =>
        {
            try { await server.RunAsync(transport, cts.Token); }
            catch (OperationCanceledException) { }
        });
        var client = await McpClient.CreateAsync(new StreamClientTransport(toServer.Writer.AsStream(), toClient.Reader.AsStream()));
        var rigged = new McpRig(client, run, app);
        rigged._stop.Token.Register(cts.Cancel);
        return rigged;
    }

    /// <summary>Calls a tool and parses the text of its result as JSON.</summary>
    public async Task<(bool IsError, string Text)> CallAsync(string tool, Dictionary<string, object?>? args = null, IProgress<ModelContextProtocol.ProgressNotificationValue>? progress = null, CancellationToken ct = default)
    {
        var result = await Client.CallToolAsync(tool, args, progress, cancellationToken: ct);
        string text = string.Concat(result.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(c => c.Text));
        return (result.IsError == true, text);
    }

    public static JsonDocument Json(string text) => JsonDocument.Parse(text);

    public async ValueTask DisposeAsync()
    {
        await Client.DisposeAsync();
        _stop.Cancel();
        await Task.WhenAny(_serverRun, Task.Delay(TimeSpan.FromSeconds(5)));
        if (_app is not null) await _app.DisposeAsync();
        _stop.Dispose();
    }
}
