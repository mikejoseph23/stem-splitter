using System.CommandLine;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using StemSplitter.Core.Commands;

namespace StemSplitter.Cli.Mcp;

/// <summary>
/// <c>stem-splitter mcp</c>: serves the command catalog as MCP tools on this process's stdin and stdout. Stdout carries
/// protocol messages and nothing else; the server's log goes to stderr and to <c>mcp.log</c> in the logs folder.
/// </summary>
internal static class McpVerb
{
    /// <summary>The log file's name inside the logs folder.</summary>
    public const string LogFileName = "mcp.log";

    /// <summary>Builds the verb.</summary>
    /// <param name="bus">The routing bus (made when the first tool is called, not before).</param>
    /// <param name="logsRoot">The logs folder.</param>
    /// <param name="currentDirectory">What a relative path argument is relative to.</param>
    /// <param name="stderr">Where log lines go besides the file.</param>
    public static Command Create(Func<ICommandBus> bus, Func<string> logsRoot, string currentDirectory, TextWriter stderr)
    {
        var command = new Command("mcp", "Run an MCP server on stdin and stdout, with one tool per command. Add it to an MCP client: claude mcp add stem-splitter -- stem-splitter mcp");
        command.SetAction(async (_, ct) =>
        {
            using var loggers = LoggerFactory.Create(b =>
            {
                b.SetMinimumLevel(LogLevel.Information);
                b.AddProvider(new McpLogProvider(stderr, () => Path.Combine(logsRoot(), LogFileName)));
            });
            var transport = new StreamServerTransport(Console.OpenStandardInput(), Console.OpenStandardOutput(), "stem-splitter");
            try
            {
                await new McpCommandServer(new LazyBus(bus), currentDirectory, loggers).RunAsync(transport, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { /* Ctrl-C or the client closing the pipe */ }
            return 0;
        });
        return command;
    }

    /// <summary>Defers building the real bus (and with it the host) until a tool is called, so listing tools is instant.</summary>
    private sealed class LazyBus : ICommandBus
    {
        private readonly Lazy<ICommandBus> _bus;

        public LazyBus(Func<ICommandBus> make) => _bus = new Lazy<ICommandBus>(make);

        public IReadOnlyList<CommandSpec> Catalog => CommandCatalog.All;

        public Task<System.Text.Json.JsonElement> ExecuteAsync(string name, System.Text.Json.JsonElement args, IProgress<CommandProgress>? progress, CancellationToken ct) =>
            _bus.Value.ExecuteAsync(name, args, progress, ct);
    }
}
