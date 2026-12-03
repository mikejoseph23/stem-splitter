#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text.Json;
using ModelContextProtocol;
using StemSplitter.Core.Commands;

namespace StemSplitter.Cli.Tests.Mcp;

/// <summary>Progress notifications and cancellation, against a bus that behaves like a long command.</summary>
public class McpLongCommandTests
{
    /// <summary>A bus whose every command reports progress, then waits until it is told to finish or is cancelled.</summary>
    private sealed class SlowBus : ICommandBus
    {
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Finish = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IReadOnlyList<CommandSpec> Catalog => CommandCatalog.All;

        public async Task<JsonElement> ExecuteAsync(string name, JsonElement args, IProgress<CommandProgress>? progress, CancellationToken ct)
        {
            progress?.Report(new CommandProgress("Reading the file", 0.1));
            progress?.Report(new CommandProgress("Separating", 0.5));
            progress?.Report(new CommandProgress("Still going")); // no fraction
            progress?.Report(new CommandProgress("Separating", 0.5)); // not an increase
            Started.TrySetResult();
            try { await Finish.Task.WaitAsync(ct); }
            catch (OperationCanceledException)
            {
                Cancelled.TrySetResult();
                throw;
            }
            return CommandJson.ToElement(new { id = "t" });
        }
    }

    private sealed class Collector : IProgress<ProgressNotificationValue>
    {
        public readonly List<ProgressNotificationValue> Seen = new();

        public void Report(ProgressNotificationValue value)
        {
            lock (Seen) Seen.Add(value);
        }
    }

    [Fact]
    public async Task Progress_reaches_a_client_that_asked_for_it_in_order_and_before_the_result()
    {
        var bus = new SlowBus();
        await using var mcp = await McpRig.StartAsync(bus, Path.GetTempPath());
        var progress = new Collector();

        var call = mcp.CallAsync("models_install", new() { ["id"] = "htdemucs" }, progress);
        await bus.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        // The SDK client handles every incoming message on a task of its own and stops listening for a call's progress when
        // its reply is handled, so a notification still in flight when the reply arrives is lost (a slow machine loses all
        // four). Let the command finish only after the client has seen what the command reported while it ran: that is
        // also what the test is named for.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            lock (progress.Seen) if (progress.Seen.Count >= 4) break;
            await Task.Delay(10);
        }
        bus.Finish.SetResult();
        var (isError, _) = await call.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(isError);

        ProgressNotificationValue[] seen;
        lock (progress.Seen) seen = progress.Seen.ToArray();
        // The client's SDK hands notifications to the handler concurrently, so arrival order is not send order. What the
        // server controls is the value: strictly increasing with every notification, so sorting by it gives the send order.
        seen = seen.OrderBy(s => s.Progress).ToArray();
        Assert.Equal(["Reading the file", "Separating", "Still going", "Separating"], seen.Select(s => s.Message!).ToArray());
        Assert.Equal(0.1f, seen[0].Progress, 3);
        Assert.Equal(1f, seen[0].Total);
        Assert.Null(seen[2].Total); // no fraction known
        Assert.Equal(seen.Length, seen.Select(s => s.Progress).Distinct().Count()); // every one is a real increase
    }

    [Fact]
    public async Task A_client_that_did_not_ask_for_progress_gets_none_and_the_call_still_works()
    {
        var bus = new SlowBus();
        await using var mcp = await McpRig.StartAsync(bus, Path.GetTempPath());
        bus.Finish.SetResult();
        var (isError, text) = await mcp.CallAsync("bench").WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(isError);
        Assert.Contains("\"id\": \"t\"", text);
    }

    [Fact]
    public async Task Cancelling_the_call_cancels_the_command()
    {
        var bus = new SlowBus();
        await using var mcp = await McpRig.StartAsync(bus, Path.GetTempPath());
        using var cts = new CancellationTokenSource();

        var call = mcp.CallAsync("split", new() { ["input"] = "song.mp3" }, ct: cts.Token);
        await bus.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cts.Cancel();

        await bus.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10)); // the command saw the cancellation
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call.WaitAsync(TimeSpan.FromSeconds(10)));

        // The server is still serving.
        bus.Finish.SetResult();
        Assert.False((await mcp.CallAsync("doctor")).IsError);
    }

    [Fact]
    public async Task An_exception_from_the_bus_is_an_error_result_with_its_message()
    {
        var bus = new ThrowingBus();
        await using var mcp = await McpRig.StartAsync(bus, Path.GetTempPath());
        var (isError, text) = await mcp.CallAsync("doctor");
        Assert.True(isError);
        Assert.Equal("The disk is on fire.", text);
    }

    private sealed class ThrowingBus : ICommandBus
    {
        public IReadOnlyList<CommandSpec> Catalog => CommandCatalog.All;

        public Task<JsonElement> ExecuteAsync(string name, JsonElement args, IProgress<CommandProgress>? progress, CancellationToken ct) =>
            throw new IOException("The disk is on fire.");
    }
}
