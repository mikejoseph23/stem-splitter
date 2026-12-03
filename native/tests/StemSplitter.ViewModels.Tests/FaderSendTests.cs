#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Collections.Concurrent;
using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.ViewModels.Commands;
using StemSplitter.ViewModels.Mock;
using StemSplitter.ViewModels.State;

namespace StemSplitter.ViewModels.Tests;

/// <summary>
/// A fader being dragged: its commands are coalesced (one in flight, the latest next, the last value always sent), and
/// the player's echo of an older gain never pulls the fader back while a move is still on its way.
/// </summary>
public class FaderSendTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 17, 0, 0, TimeSpan.Zero);

    /// <summary>The mock's bus, except that gain commands wait until the test lets them through (a slow round trip).</summary>
    private sealed class HeldGainBus(MockSession mock) : ICommandBus
    {
        private readonly ConcurrentQueue<(string Name, JsonElement Args, TaskCompletionSource Go)> _held = new();

        public bool Holding { get; set; } = true;

        public IReadOnlyList<CommandSpec> Catalog => mock.Catalog;

        public int HeldCount => _held.Count;

        public async Task<JsonElement> ExecuteAsync(string name, JsonElement args, IProgress<CommandProgress>? progress, CancellationToken ct)
        {
            if (Holding && name is UiCommandNames.StemGain or UiCommandNames.MasterGain or UiCommandNames.MonitorSet)
            {
                var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _held.Enqueue((name, args, go));
                await go.Task;
            }
            return await mock.ExecuteAsync(name, args, progress, ct);
        }

        /// <summary>Lets the oldest held command through; returns its arguments.</summary>
        public JsonElement ReleaseOne()
        {
            Assert.True(_held.TryDequeue(out var held), "no command was waiting");
            held.Go.SetResult();
            return held.Args;
        }
    }

    private static async Task<(MockSession Mock, HeldGainBus Bus, MainWindowViewModel Vm)> Loaded()
    {
        var mock = new MockSession(null, () => Now);
        var bus = new HeldGainBus(mock);
        var vm = new MainWindowViewModel(bus, mock, new ImmediateDispatcher(), mock.Scenario, () => Now, gainInterval: TimeSpan.Zero);
        await vm.OpenPath("/music/Some Song.mp3");
        mock.Advance(1.5);
        return (mock, bus, vm);
    }

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out");
            await Task.Delay(5);
        }
    }

    [Fact]
    public async Task Moves_made_while_one_is_in_flight_collapse_to_the_latest_and_the_last_value_always_goes_out()
    {
        var sent = new List<int>();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sender = new LatestValueSender<int>(async v =>
        {
            lock (sent) sent.Add(v);
            if (v == 1) await gate.Task;
        }, TimeSpan.Zero);

        sender.Post(1);                                  // goes out at once
        for (var v = 2; v <= 20; v++) sender.Post(v);    // the drag goes on while it is in flight
        Assert.True(sender.IsBusy);
        Assert.Equal([1], sent);

        gate.SetResult();
        await sender.Idle;
        Assert.Equal([1, 20], sent);                     // two commands, not twenty, ending on the value let go at
        Assert.False(sender.IsBusy);
    }

    [Fact]
    public async Task Sends_are_spaced_by_the_interval()
    {
        var times = new List<DateTime>();
        var sender = new LatestValueSender<int>(v => { lock (times) times.Add(DateTime.UtcNow); return Task.CompletedTask; }, TimeSpan.FromMilliseconds(40));
        sender.Post(1);
        await Task.Delay(5);
        sender.Post(2);
        sender.Post(3);
        await sender.Idle;
        Assert.Equal(2, times.Count);
        // Windows timers fire on the 15.6 ms clock tick, so a 40 ms delay can end a tick early (33 ms was seen on a VM): the
        // interval is a rate limit for the wire, not a promise to the millisecond.
        double slack = OperatingSystem.IsWindows() ? 16 : 5;
        Assert.True(times[1] - times[0] >= TimeSpan.FromMilliseconds(40 - slack), $"only {(times[1] - times[0]).TotalMilliseconds} ms apart");
    }

    [Fact]
    public async Task The_players_older_gain_does_not_pull_a_strip_back_while_its_move_is_in_flight()
    {
        var (mock, bus, vm) = await Loaded();
        var bass = vm.Strips[1];

        bass.GainDb = -12;                                // the fader moved; the command is on its way
        Assert.Equal(1, bus.HeldCount);
        Assert.Equal(0, mock.Current.Stems[1].GainDb);   // the player has not heard yet

        // Something else changes meanwhile (another strip muted), so the window applies the player's state.
        await vm.Strips[0].ToggleMute();
        Assert.True(mock.Current.Stems[0].Mute);
        Assert.Equal(-12, bass.GainDb);                   // still where the user put it, not the player's 0
        Assert.True(bass.IsSendingGain);

        bus.ReleaseOne();
        await Until(() => !bass.IsSendingGain);
        Assert.Equal(-12, mock.Current.Stems[1].GainDb);
        vm.Apply(mock.Current);
        Assert.Equal(-12, bass.GainDb);
    }

    [Fact]
    public async Task Once_nothing_is_in_flight_the_players_gain_is_shown_again()
    {
        var (mock, bus, vm) = await Loaded();
        bus.Holding = false;
        vm.Strips[2].GainDb = -6;
        await vm.Strips[2].GainSent;
        Assert.False(vm.Strips[2].IsSendingGain);

        // Another client (the CLI, say) moves the same stem: the strip follows.
        await mock.ExecuteAsync(UiCommandNames.StemGain, JsonSerializer.SerializeToElement(new { stem = "other", db = -20 }), null, CancellationToken.None);
        Assert.Equal(-20, vm.Strips[2].GainDb);
    }

    [Fact]
    public void A_track_whose_chunk_list_has_not_arrived_yet_shows_without_failing()
    {
        // The first snapshot of a load can name the track before its chunk flags exist. Applying it ran off the end of
        // the empty list (on the UI thread, which ends the app).
        var mock = new MockSession(null, () => Now);
        var vm = new MainWindowViewModel(mock, mock, new ImmediateDispatcher(), mock.Scenario, () => Now);
        var track = new TrackInfo { Id = "abc-htdemucs", Title = "Odd File", Sources = ["drums", "bass", "other", "vocals"], Duration = 30, NumSamples = 1_323_000 };
        foreach (var status in new[] { PlayerStatus.Ready, PlayerStatus.Paused, PlayerStatus.Playing })
        {
            vm.Apply(new PlayerSnapshot { Status = status, Track = track, Duration = 30, Position = 12 });
            Assert.Equal(StatusKind.Separating, vm.Status.Kind);
            Assert.Contains("Ready to 0:00", vm.Status.Sub);
        }
    }

    [Fact]
    public async Task The_master_and_input_faders_hold_their_value_the_same_way()
    {
        var (mock, bus, vm) = await Loaded();

        vm.Master.GainDb = -9;
        vm.Input.GainDb = -15;
        Assert.Equal(2, bus.HeldCount);
        vm.Apply(mock.Current);                           // the player still says 0 for both
        Assert.Equal(-9, vm.Master.GainDb);
        Assert.Equal(-15, vm.Input.GainDb);

        bus.ReleaseOne();
        bus.ReleaseOne();
        await Until(() => !vm.Master.IsSendingGain && !vm.Input.IsSendingGain);
        Assert.Equal(-9, mock.Current.MasterDb);
        Assert.Equal(-15, mock.Current.Monitor.GainDb);
    }
}
