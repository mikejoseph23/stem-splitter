using System.CommandLine;
using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Localization;
using StemSplitter.Hosting;
using StemSplitter.Hosting.Control;

namespace StemSplitter.Cli;

/// <summary>
/// The <c>stem-splitter</c> command line. Every catalog command is a verb (<see cref="VerbBuilder"/>), run through a
/// <see cref="RoutingCommandBus"/>: remote commands go to a running app or host, batch commands go to the running host
/// when there is one and run in this process when there is not. <c>host</c> is the one verb that is not a catalog
/// command: it runs the headless host in the foreground.
/// </summary>
public sealed class CliApp
{
    /// <summary>Exit code when a command fails.</summary>
    public const int Failed = 1;

    /// <summary>Exit code when the command line is wrong.</summary>
    public const int UsageError = 2;

    /// <summary>Exit code when the user cancelled (Ctrl-C).</summary>
    public const int Cancelled = 130;

    private readonly CliOptions _options;

    /// <summary>Builds the app over its surroundings.</summary>
    public CliApp(CliOptions options) => _options = options;

    private string Cwd => _options.CurrentDirectory ?? Environment.CurrentDirectory;

    /// <summary>Parses and runs a command line. Returns the process exit code.</summary>
    public async Task<int> RunAsync(string[] args, CancellationToken ct = default)
    {
        await using var session = new Session(_options);
        var root = BuildRoot(session, out _);
        var config = new InvocationConfiguration
        {
            Output = _options.Out,
            Error = _options.Err,
            ProcessTerminationTimeout = TimeSpan.FromSeconds(40), // the host needs time to stop its worker
        };
        return await root.Parse(args).InvokeAsync(config, ct).ConfigureAwait(false);
    }

    /// <summary>The command tree and the generated verbs, for tests that compare them to the catalog. <c>host</c> is in the tree but is not a verb.</summary>
    internal static RootCommand Describe(CliOptions options, out IReadOnlyList<Verb> verbs) =>
        BuildRootStatic(new Session(options), options, out verbs);

    private RootCommand BuildRoot(Session session, out IReadOnlyList<Verb> verbs) => BuildRootStatic(session, _options, out verbs);

    private static RootCommand BuildRootStatic(Session session, CliOptions options, out IReadOnlyList<Verb> verbs)
    {
        var root = new RootCommand("Split music into stems, control the player, and run the headless host.");
        string cwd = options.CurrentDirectory ?? Environment.CurrentDirectory;
        verbs = VerbBuilder.Build(root, (verb, parsed, ct) => RunVerbAsync(session, options, cwd, verb, parsed, ct));

        var host = new Command("host", "Run the player, the job worker and the control socket in this terminal, with no window. For scripts and tests.");
        host.SetAction((_, ct) => RunHostAsync(session, options, ct));
        root.Add(host);
        root.Add(Mcp.McpVerb.Create(() => session.Router, () => session.App.Host.Get<StemSplitter.Core.Platform.IAppPaths>().LogsRoot, cwd, options.Err));
        return root;
    }

    private static async Task<int> RunVerbAsync(Session session, CliOptions options, string cwd, Verb verb, ParseResult parsed, CancellationToken ct)
    {
        bool json = parsed.GetValue(verb.Json);
        JsonElement args;
        try { args = verb.Bind(parsed, cwd); }
        catch (UsageException ex)
        {
            options.Err.WriteLine($"Error: {ex.Message}");
            return UsageError;
        }

        try
        {
            var result = await session.Router.ExecuteAsync(verb.Spec.Name, args, new ConsoleProgress(options.Err), ct).ConfigureAwait(false);
            if (CommandJson.ErrorOf(result) is { } error)
            {
                if (json) options.Out.WriteLine(Formatter.Pretty(result));
                else
                {
                    options.Err.WriteLine($"Error: {error}");
                    if (CommandJson.ErrorDetailOf(result) is { } detail) options.Err.WriteLine($"  ({detail})");
                    // The sentence is for people in the window; whoever types commands can stay in the terminal.
                    if (CommandJson.ErrorCodeOf(result) == EngineException.ModelNotSetUpCode) options.Err.WriteLine($"  {CoreText.Get("Engine.HtdemucsMissing")}");
                }
                return Failed;
            }
            if (json) options.Out.WriteLine(Formatter.Pretty(result));
            else Formatter.Write(verb.Spec.Name, result, options.Out);
            return 0;
        }
        catch (OperationCanceledException)
        {
            options.Err.WriteLine("Cancelled.");
            return Cancelled;
        }
    }

    private static async Task<int> RunHostAsync(Session session, CliOptions options, CancellationToken ct)
    {
        session.StaysOpen = true;
        var app = session.App;
        try
        {
            options.Out.WriteLine("Starting the host. Loading the model can take a few seconds.");
            options.Out.Flush();
            await app.Control.EnsureFreeAsync(ct).ConfigureAwait(false); // a second host must not load a second model
            await app.StartAsync(ct).ConfigureAwait(false);
            await app.Control.StartAsync(ct).ConfigureAwait(false);
        }
        catch (ControlEndpointException ex)
        {
            options.Err.WriteLine($"Error: {ex.Message}");
            await app.StopAsync().ConfigureAwait(false);
            return Failed;
        }
        catch (OperationCanceledException)
        {
            await app.StopAsync().ConfigureAwait(false);
            return Cancelled;
        }

        try
        {
            options.Out.WriteLine($"Stem Splitter host is running. Control socket: {app.Control.Endpoint}");
            if (app.ModelProblem is { } problem)
                options.Out.WriteLine($"No model is loaded yet: {problem}");
            options.Out.WriteLine("Press Ctrl-C to stop.");
            options.Out.Flush();
            try { await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { /* the signal to stop */ }
        }
        finally
        {
            await app.StopAsync().ConfigureAwait(false);
        }
        options.Out.WriteLine("Stem Splitter host stopped.");
        return 0;
    }

    /// <summary>One run of the command line: the host container (built on first use), and the router that talks to it or to a running host.</summary>
    private sealed class Session : IAsyncDisposable
    {
        private readonly CliOptions _options;
        private AppHost? _app;
        private RoutingCommandBus? _router;

        public Session(CliOptions options) => _options = options;

        /// <summary>The in-process host. Built, not started: batch commands start what they need.</summary>
        public AppHost App => _app ??= AppHost.Create(_options.Host with { MovesSongs = StaysOpen });

        /// <summary>Set by <c>host</c> before anything else: it moves the songs of older versions. A single command leaves them where they are.</summary>
        public bool StaysOpen { get; set; }

        public RoutingCommandBus Router => _router ??= new RoutingCommandBus(
            RoutingCommandBus.ConnectorFor(App.Host.Get<StemSplitter.Core.Platform.IAppPaths>().ControlEndpoint),
            _ => Task.FromResult(App.Commands));

        public async ValueTask DisposeAsync()
        {
            if (_router is not null) await _router.DisposeAsync().ConfigureAwait(false);
            if (_app is not null) await _app.DisposeAsync().ConfigureAwait(false);
        }
    }
}
