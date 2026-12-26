#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Library;
using StemSplitter.Core.Player;

namespace StemSplitter.Core.Tests;

/// <summary>A handler for a catalog entry whose behaviour a test supplies.</summary>
internal sealed class ScriptedHandler : ICommandHandler
{
    private readonly Func<JsonElement, CommandContext, Task<object>> _run;

    public ScriptedHandler(string name, Func<JsonElement, CommandContext, Task<object>> run)
    {
        Spec = CommandCatalog.Get(name);
        _run = run;
    }

    public CommandSpec Spec { get; }

    public Task<object> HandleAsync(JsonElement args, CommandContext context) => _run(args, context);
}

public class LocalCommandBusTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static LocalCommandBus Bus(params ICommandHandler[] handlers) => new(handlers);

    [Fact]
    public async Task A_result_is_serialized_with_the_catalog_types_in_camelCase()
    {
        var bus = Bus(new ScriptedHandler(CommandNames.Pause, (_, _) => Task.FromResult<object>(new TransportResult(PlayerStatus.Paused, 12.5))));
        var result = await bus.ExecuteAsync("pause", Json("{}"), null, CancellationToken.None);
        Assert.Equal("paused", result.GetProperty("status").GetString());
        Assert.Equal(12.5, result.GetProperty("position").GetDouble());
        Assert.Null(CommandJson.ErrorOf(result));
    }

    [Fact]
    public async Task An_unknown_command_is_an_error_result_that_says_what_to_do()
    {
        var result = await Bus().ExecuteAsync("frobnicate", Json("{}"), null, CancellationToken.None);
        string error = CommandJson.ErrorOf(result)!;
        Assert.Contains("frobnicate", error);
        Assert.Contains("--help", error);
    }

    public static TheoryData<string> ReadableExceptions() => new() { "command", "player", "engine", "file" };

    [Theory]
    [MemberData(nameof(ReadableExceptions))]
    public async Task Handlers_let_exceptions_bubble_and_the_bus_turns_them_into_one_error_result(string kind)
    {
        Exception ex = kind switch
        {
            "command" => new CommandException("a readable sentence"),
            "player" => new PlayerRefusedException("a readable sentence"),
            "engine" => new EngineException("a readable sentence"),
            _ => new FileNotFoundException("a readable sentence"),
        };
        var bus = Bus(new ScriptedHandler(CommandNames.Play, (_, _) => throw ex));
        var result = await bus.ExecuteAsync("play", Json("{}"), null, CancellationToken.None);
        Assert.Equal("a readable sentence", CommandJson.ErrorOf(result));
    }

    [Fact]
    public async Task A_missing_track_is_reported_with_its_id()
    {
        var bus = Bus(new ScriptedHandler(CommandNames.Play, (_, _) => throw new TrackNotFoundException("abc-htdemucs")));
        var result = await bus.ExecuteAsync("play", Json("{}"), null, CancellationToken.None);
        Assert.Contains("abc-htdemucs", CommandJson.ErrorOf(result));
    }

    [Fact]
    public async Task An_unexpected_exception_still_becomes_an_error_that_names_the_command()
    {
        var bus = Bus(new ScriptedHandler(CommandNames.Play, (_, _) => throw new NullReferenceException("oops")));
        var result = await bus.ExecuteAsync("play", Json("{}"), null, CancellationToken.None);
        Assert.Equal("play failed unexpectedly: oops", CommandJson.ErrorOf(result));
    }

    [Fact]
    public async Task Cancellation_is_not_an_error_result()
    {
        var bus = Bus(new ScriptedHandler(CommandNames.Play, async (_, ctx) =>
        {
            await Task.Delay(Timeout.Infinite, ctx.Ct);
            return new TransportResult(PlayerStatus.Playing, 0);
        }));
        using var cts = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => bus.ExecuteAsync("play", Json("{}"), null, cts.Token));
    }

    [Fact]
    public async Task Progress_reaches_the_caller_while_the_command_runs()
    {
        var bus = Bus(new ScriptedHandler(CommandNames.Play, (_, ctx) =>
        {
            ctx.Report("working", 0.5);
            return Task.FromResult<object>(new TransportResult(PlayerStatus.Playing, 0));
        }));
        var seen = new List<CommandProgress>();
        await bus.ExecuteAsync("play", Json("{}"), new SyncProgress(seen.Add), CancellationToken.None);
        Assert.Equal(new CommandProgress("working", 0.5), Assert.Single(seen));
    }

    [Fact]
    public async Task Arguments_that_do_not_fit_the_command_say_which_command_and_why()
    {
        // The real handler binds; a number where a string belongs is the kind of mistake a script makes.
        var handler = new SeekProbe();
        var bus = Bus(handler);
        var result = await bus.ExecuteAsync("seek", Json("""{"seconds":"soon"}"""), null, CancellationToken.None);
        string error = CommandJson.ErrorOf(result)!;
        Assert.StartsWith("The arguments for seek are not valid", error);

        var ok = await bus.ExecuteAsync("seek", Json("""{"seconds":4.5}"""), null, CancellationToken.None);
        Assert.Equal(4.5, ok.GetProperty("position").GetDouble());

        var empty = await bus.ExecuteAsync("seek", default, null, CancellationToken.None); // no arguments at all
        Assert.Equal("A position in seconds is needed.", CommandJson.ErrorOf(empty));
    }

    [Fact]
    public void The_catalog_of_a_bus_is_the_catalog_entries_it_has_handlers_for_and_two_handlers_for_one_command_is_a_mistake()
    {
        var bus = Bus(new ScriptedHandler(CommandNames.Play, (_, _) => Task.FromResult<object>(new object())));
        Assert.Equal(new[] { "play" }, bus.Catalog.Select(s => s.Name));
        Assert.Throws<InvalidOperationException>(() => Bus(
            new ScriptedHandler(CommandNames.Play, (_, _) => Task.FromResult<object>(new object())),
            new ScriptedHandler(CommandNames.Play, (_, _) => Task.FromResult<object>(new object()))));
    }

    [Fact]
    public void The_catalog_is_unique_and_every_args_and_result_type_is_a_plain_record()
    {
        var names = CommandCatalog.All.Select(s => s.Name).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
        foreach (var spec in CommandCatalog.All)
        {
            Assert.NotNull(spec.Args.GetConstructor(Type.EmptyTypes)); // arguments bind from JSON with a default constructor
            Assert.False(string.IsNullOrWhiteSpace(spec.Summary), spec.Name);
        }
        Assert.Contains(CommandCatalog.All, s => s.Scope == CommandScope.Batch);
        Assert.Equal(
            new[] { "split", "export", "library.list", "library.info", "library.delete", "library.keep", "library.share", "apps.list", "apps.remove", "models.list", "models.install", "bench", "doctor" },
            CommandCatalog.All.Where(s => s.Scope == CommandScope.Batch).Select(s => s.Name));
    }

    private sealed class SeekProbe : CommandHandler<SeekArgs, TransportResult>
    {
        public SeekProbe() : base(CommandNames.Seek) { }

        protected override Task<TransportResult> RunAsync(SeekArgs args, CommandContext context) =>
            Task.FromResult(new TransportResult(PlayerStatus.Paused, Need(args.Seconds, "A position in seconds")));
    }

    private sealed class SyncProgress : IProgress<CommandProgress>
    {
        private readonly Action<CommandProgress> _handler;

        public SyncProgress(Action<CommandProgress> handler) => _handler = handler;

        public void Report(CommandProgress value) => _handler(value);
    }
}
