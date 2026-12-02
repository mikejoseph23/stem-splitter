#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Player;
using StemSplitter.Hosting.Control;

namespace StemSplitter.Hosting.Tests.Integration;

/// <summary>
/// <c>subscribe</c> over the real control socket on a host built with fakes: every state change the player announces
/// arrives, once and in order, and a client that joins late is given the current state before anything else.
/// </summary>
[Collection("control-socket")]
public class SubscribeTests : IAsyncLifetime
{
    private CommandRig _rig = null!;
    private readonly List<RemoteCommandBus> _clients = new();

    public async ValueTask InitializeAsync()
    {
        _rig = await CommandRig.StartAsync();
        await _rig.App.Control.StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var client in _clients) await client.DisposeAsync();
        await _rig.DisposeAsync();
    }

    /// <summary>What a state is, apart from the position (which moves without announcing itself).</summary>
    private static string Describe(PlayerSnapshotWire s) =>
        $"{s.Status} track={s.Track?.Id ?? "-"} chunks={string.Join("", s.ChunksReady.Select(r => r ? 1 : 0))} master={s.MasterDb} " +
        string.Join(" ", s.Stems.Select(x => $"{x.Name}:{x.GainDb}{(x.Mute ? "M" : "")}{(x.Solo ? "S" : "")}")) + $" error={s.Error ?? "-"}";

    private static string Describe(JsonElement wire) => Describe(wire.Deserialize<PlayerSnapshotWire>(CommandJson.Options)!);

    private sealed class Listener
    {
        public readonly RemoteCommandBus Bus;
        public readonly List<string> Seen = new();
        public string First = "";

        public Listener(RemoteCommandBus bus) => Bus = bus;
    }

    private async Task<Listener> Join()
    {
        var bus = await RemoteCommandBus.TryConnectAsync(_rig.App.Control.Endpoint);
        Assert.NotNull(bus);
        _clients.Add(bus!);
        var listener = new Listener(bus!);
        bus!.StateChanged += state => { lock (listener.Seen) listener.Seen.Add(Describe(state)); };
        listener.First = Describe(await bus.SubscribeAsync());
        return listener;
    }

    private async Task Do(RemoteCommandBus via, string name, object? args = null)
    {
        var result = await via.ExecuteAsync(name, JsonSerializer.SerializeToElement(args ?? new { }, CommandJson.Options), null, CancellationToken.None);
        Assert.True(CommandJson.ErrorOf(result) is null, $"{name} failed: {CommandJson.ErrorOf(result)}");
    }

    private static async Task Until(Func<bool> condition, string what)
    {
        for (int i = 0; i < 400 && !condition(); i++) await Task.Delay(25);
        Assert.True(condition(), what);
    }

    [Fact]
    public async Task Every_state_change_arrives_once_and_in_order_and_a_late_subscriber_starts_from_the_current_state()
    {
        var truth = new List<string>(); // what the player announced, in process, in the order it announced it
        _rig.App.Player.Changed += s => { lock (truth) truth.Add(Describe(CommandWire.Snapshot(s))); };

        var early = await Join();
        Assert.StartsWith("Empty", early.First);

        var track = _rig.MakeTrack("song", samples: 441_000, chunk: 441_000);
        await Do(early.Bus, "load", new { id = track.Id });
        await Do(early.Bus, "play");
        await Do(early.Bus, "stem.mute", new { stem = "bass", on = true });
        await Do(early.Bus, "stem.solo", new { stem = "vocals", on = true });
        await Do(early.Bus, "stem.gain", new { stem = "drums", db = -9.0 });
        await Do(early.Bus, "master.gain", new { db = -4.0 });
        await Do(early.Bus, "pause");
        await Do(early.Bus, "mixer.reset");

        int announced;
        lock (truth) announced = truth.Count;
        Assert.True(announced >= 8, $"expected at least one change per command, the player announced {announced}");
        await Until(() => { lock (early.Seen) return early.Seen.Count >= announced; }, "the early subscriber never received every change");
        lock (truth) lock (early.Seen)
        {
            Assert.Equal(truth, early.Seen);
            // The statuses really did go through load, play and pause.
            Assert.Contains(truth, t => t.StartsWith("Ready"));
            Assert.Contains(truth, t => t.StartsWith("Playing"));
            Assert.Contains(truth, t => t.StartsWith("Paused"));
        }

        // A client that joins now is told where things stand first, then gets what happens next.
        var late = await Join();
        Assert.Equal(Describe(await _rig.Ok<PlayerSnapshotWire>("status")), late.First);
        lock (truth) Assert.Equal(truth[^1], late.First);
        lock (late.Seen) Assert.Empty(late.Seen);

        int before;
        lock (truth) before = truth.Count;
        await Do(late.Bus, "stem.mute", new { stem = "drums", on = true });
        await Do(late.Bus, "play");
        await Do(late.Bus, "pause");
        int after;
        lock (truth) after = truth.Count;
        Assert.True(after - before >= 3);

        await Until(() => { lock (late.Seen) return late.Seen.Count >= after - before; }, "the late subscriber never received the later changes");
        await Until(() => { lock (early.Seen) return early.Seen.Count >= after; }, "the early subscriber never received the later changes");
        lock (truth) lock (late.Seen) lock (early.Seen)
        {
            Assert.Equal(truth.Skip(before).ToList(), late.Seen);
            Assert.Equal(truth, early.Seen);
        }
    }

    [Fact]
    public async Task A_client_that_never_subscribed_is_not_sent_state_changes()
    {
        var bystander = await RemoteCommandBus.TryConnectAsync(_rig.App.Control.Endpoint);
        _clients.Add(bystander!);
        var got = new List<JsonElement>();
        bystander!.StateChanged += s => { lock (got) got.Add(s); };

        var subscriber = await Join();
        await Do(bystander, "load", new { id = _rig.MakeTrack().Id });
        await Until(() => { lock (subscriber.Seen) return subscriber.Seen.Count > 0; }, "the subscriber heard nothing");
        await Task.Delay(200);
        lock (got) Assert.Empty(got);
    }
}
