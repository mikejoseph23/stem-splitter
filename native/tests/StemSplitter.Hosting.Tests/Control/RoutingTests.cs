#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Hosting.Control;

namespace StemSplitter.Hosting.Tests;

public class RoutingTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    /// <summary>A bus that says which one answered.</summary>
    private sealed class LabelledBus : ICommandBus
    {
        private readonly string _label;

        public LabelledBus(string label) => _label = label;

        public IReadOnlyList<CommandSpec> Catalog => CommandCatalog.All;

        public Task<JsonElement> ExecuteAsync(string name, JsonElement args, IProgress<CommandProgress>? progress, CancellationToken ct) =>
            Task.FromResult(Json($$"""{"via":"{{_label}}","command":"{{name}}"}"""));
    }

    private sealed class Counts
    {
        public int Connects;
        public int LocalBuilds;
    }

    private static RoutingCommandBus Router(bool hostRunning, Counts counts) => new(
        _ =>
        {
            counts.Connects++;
            return Task.FromResult<ICommandBus?>(hostRunning ? new LabelledBus("host") : null);
        },
        _ =>
        {
            counts.LocalBuilds++;
            return Task.FromResult<ICommandBus>(new LabelledBus("local"));
        });

    private static async Task<string?> Via(RoutingCommandBus router, string command)
    {
        var result = await router.ExecuteAsync(command, Json("{}"), null, CancellationToken.None);
        return CommandJson.ErrorOf(result) ?? result.GetProperty("via").GetString();
    }

    [Fact]
    public async Task A_remote_command_goes_to_the_running_host()
    {
        var counts = new Counts();
        await using var router = Router(hostRunning: true, counts);
        Assert.Equal("host", await Via(router, "play"));
        Assert.True(router.UsedRemote);
        Assert.Equal(0, counts.LocalBuilds);
    }

    [Fact]
    public async Task A_remote_command_with_no_host_fails_with_the_sentence_that_says_how_to_start_one()
    {
        var counts = new Counts();
        await using var router = Router(hostRunning: false, counts);
        string? error = await Via(router, "play");
        Assert.Equal(CommandCatalog.NoHostSentence, error);
        Assert.Contains("stem-splitter host", error);
        Assert.Equal(0, counts.LocalBuilds); // and nothing was built to find that out
        Assert.False(router.UsedRemote);
    }

    [Fact]
    public async Task A_batch_command_goes_to_the_running_host_so_only_one_model_is_in_memory()
    {
        var counts = new Counts();
        await using var router = Router(hostRunning: true, counts);
        Assert.Equal("host", await Via(router, "split"));
        Assert.Equal("host", await Via(router, "library.list"));
        Assert.Equal(0, counts.LocalBuilds);
    }

    [Fact]
    public async Task A_batch_command_with_no_host_runs_in_this_process_which_is_built_once()
    {
        var counts = new Counts();
        await using var router = Router(hostRunning: false, counts);
        Assert.Equal("local", await Via(router, "split"));
        Assert.Equal("local", await Via(router, "doctor"));
        Assert.False(router.UsedRemote);
        Assert.Equal(1, counts.LocalBuilds);
        Assert.Equal(1, counts.Connects); // looked for a host once
    }

    [Fact]
    public async Task An_unknown_command_costs_nothing_and_says_what_to_do()
    {
        var counts = new Counts();
        await using var router = Router(hostRunning: true, counts);
        Assert.Contains("--help", await Via(router, "frobnicate"));
        Assert.Equal(0, counts.Connects);
        Assert.Equal(0, counts.LocalBuilds);
    }

    [Fact]
    public async Task Every_command_in_the_catalog_is_routed_by_its_scope()
    {
        foreach (var spec in CommandCatalog.All)
        {
            var counts = new Counts();
            await using var router = Router(hostRunning: false, counts);
            string? via = await Via(router, spec.Name);
            Assert.Equal(spec.Scope == CommandScope.Batch ? "local" : CommandCatalog.NoHostSentence, via);
        }
    }

    // ---------------------------------------------------------------------------------- over a real socket

    [Collection("control-socket")]
    public class OverTheSocket : IAsyncLifetime
    {
        private CommandRig _rig = null!;

        public async ValueTask InitializeAsync() => _rig = await CommandRig.StartAsync();

        public async ValueTask DisposeAsync() => await _rig.DisposeAsync();

        private RoutingCommandBus Router() => new(
            RoutingCommandBus.ConnectorFor(_rig.App.Control.Endpoint),
            _ => Task.FromResult<ICommandBus>(_rig.Bus));

        [Fact]
        public async Task With_a_host_listening_the_router_finds_it_and_without_one_it_does_not()
        {
            await using (var none = Router())
            {
                var local = await none.ExecuteAsync("doctor", Json("{}"), null, CancellationToken.None);
                Assert.False(none.UsedRemote);
                Assert.Contains("None is running in this process", local.GetProperty("socket").GetProperty("summary").GetString());
                Assert.Equal(CommandCatalog.NoHostSentence, CommandJson.ErrorOf(await none.ExecuteAsync("status", Json("{}"), null, CancellationToken.None)));
            }

            await _rig.App.Control.StartAsync();
            await using var router = Router();
            var remote = await router.ExecuteAsync("doctor", Json("{}"), null, CancellationToken.None);
            Assert.True(router.UsedRemote);
            Assert.Contains("This process is listening", remote.GetProperty("socket").GetProperty("summary").GetString());
            var status = await router.ExecuteAsync("status", Json("{}"), null, CancellationToken.None);
            Assert.Equal("empty", status.GetProperty("status").GetString());
        }

        [Fact]
        public async Task Subscribers_are_told_when_the_player_changes_and_the_first_message_is_the_current_state()
        {
            await _rig.App.Control.StartAsync();
            await using var client = (await RemoteCommandBus.TryConnectAsync(_rig.App.Control.Endpoint))!;
            var seen = new List<JsonElement>();
            client.StateChanged += state => { lock (seen) seen.Add(state); };

            var first = await client.SubscribeAsync();
            Assert.Equal("empty", first.GetProperty("status").GetString());

            var track = _rig.MakeTrack("song", samples: 441_000, chunk: 441_000);
            Assert.Null(CommandJson.ErrorOf(await client.ExecuteAsync("load", Json($$"""{"id":"{{track.Id}}"}"""), null, CancellationToken.None)));
            Assert.Null(CommandJson.ErrorOf(await client.ExecuteAsync("stem.mute", Json("""{"stem":"bass","on":true}"""), null, CancellationToken.None)));

            Assert.True(await Eventually(() =>
            {
                lock (seen)
                    return seen.Any(s => s.TryGetProperty("stems", out var stems)
                        && stems.EnumerateArray().Any(x => x.GetProperty("name").GetString() == "bass" && x.GetProperty("mute").GetBoolean()));
            }), "the mute never arrived as a state change");
        }

        private static async Task<bool> Eventually(Func<bool> condition)
        {
            for (int i = 0; i < 200; i++)
            {
                if (condition()) return true;
                await Task.Delay(25);
            }
            return false;
        }
    }
}
