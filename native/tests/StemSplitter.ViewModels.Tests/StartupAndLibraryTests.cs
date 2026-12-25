#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.ViewModels.State;

namespace StemSplitter.ViewModels.Tests;

/// <summary>What the window does while the host starts, and how the open library drawer keeps up with the folder.</summary>
public class StartupAndLibraryTests
{
    private static TrackInfo Track(string id, string title = "Song", int ready = 1) => new()
    {
        Id = id,
        Title = title,
        Sources = ["drums", "bass", "other", "vocals"],
        NumSamples = 441_000,
        Duration = 10,
        NumChunks = 1,
        ChunksReady = [ready == 1],
        Complete = ready == 1,
    };

    /// <summary>A bus that answers <c>library.list</c> and <c>settings.get</c> from what the test sets, and records what it was asked.</summary>
    private sealed class ScriptedBus : ICommandBus
    {
        public List<TrackInfo> Tracks { get; set; } = [];
        public string? Notice { get; set; }
        public bool FirstRunDone { get; set; } = true;
        public List<string> Asked { get; } = [];
        public IReadOnlyList<CommandSpec> Catalog { get; } = [];

        public Task<JsonElement> ExecuteAsync(string name, JsonElement args, IProgress<CommandProgress>? progress, CancellationToken ct)
        {
            Asked.Add(name);
            object result = name switch
            {
                "library.list" => new { tracks = Tracks, notice = Notice },
                "apps.list" => new { apps = Array.Empty<object>() },
                "settings.get" => new { firstRunDone = FirstRunDone },
                "doctor" => new
                {
                    tier = "gpu",
                    tierSentence = "This machine separates fast enough to play while it splits.",
                    engine = "coreml",
                    model = new { ok = true, summary = "ready" },
                    modelId = "htdemucs",
                    ffmpeg = new { ok = true, summary = "installed" },
                    audio = new { ok = true, summary = "plays" },
                },
                "devices.list" => new { devices = Array.Empty<object>() },
                _ => new { },
            };
            return Task.FromResult(JsonSerializer.SerializeToElement(result, Commands.BusClient.Json));
        }
    }

    private static MainWindowViewModel Make(ScriptedBus bus) => new(bus, new OfflineSession(), new ImmediateDispatcher());

    [Fact]
    public async Task The_open_drawer_reads_the_library_again_and_shows_a_track_the_other_version_made()
    {
        var bus = new ScriptedBus { Tracks = [Track("a")] };
        using var vm = Make(bus);
        await vm.Library.Open();
        Assert.Single(vm.Library.Items);

        bus.Tracks = [Track("b", "New from the browser"), Track("a")];
        vm.OnFrame(0.5);
        Assert.Single(vm.Library.Items); // not yet
        vm.OnFrame(2);
        await Task.Delay(50);
        Assert.Equal(new[] { "b", "a" }, vm.Library.Items.Select(i => i.Track.Id));
    }

    [Fact]
    public async Task A_closed_drawer_does_not_poll_and_an_unchanged_library_leaves_the_rows_alone()
    {
        var bus = new ScriptedBus { Tracks = [Track("a")] };
        using var vm = Make(bus);
        await vm.Library.Refresh();
        int asked = bus.Asked.Count(n => n == "library.list");
        vm.OnFrame(10);
        await Task.Delay(50);
        Assert.Equal(asked, bus.Asked.Count(n => n == "library.list"));

        await vm.Library.Open();
        var row = vm.Library.Items[0];
        row.AskDeleteCommand.Execute(null);
        vm.OnFrame(3);
        await Task.Delay(50);
        Assert.Same(row, vm.Library.Items[0]); // same rows, so a delete prompt that is open stays open
        Assert.True(row.IsConfirmingDelete);
    }

    [Fact]
    public async Task What_is_wrong_with_the_library_is_said_in_the_drawer_until_it_is_right_again()
    {
        var bus = new ScriptedBus { Tracks = [Track("a")], Notice = "Not enough room." };
        using var vm = Make(bus);
        await vm.Library.Open();
        Assert.Equal("Not enough room.", vm.Library.Notice);
        Assert.Single(vm.Library.Items);
        bus.Notice = null;
        await vm.Library.Refresh();
        Assert.Null(vm.Library.Notice);
    }

    [Fact]
    public async Task While_the_host_starts_the_window_says_so_and_a_drop_waits_for_it()
    {
        var bus = new ScriptedBus { FirstRunDone = false };
        using var vm = Make(bus);
        var starting = new TaskCompletionSource();
        var init = vm.InitializeAsync(starting.Task);

        Assert.True(vm.IsStarting);
        Assert.Equal("Starting up", vm.Status.Text);
        Assert.True(vm.Settings.IsOpen); // the first-run sheet is already up, in its checking state
        Assert.True(vm.Settings.IsChecking);
        vm.ReportStartup("Measuring this computer's speed");
        Assert.Equal("Measuring this computer's speed", vm.Settings.CheckingText);
        Assert.Equal("Measuring this computer's speed", vm.Status.Sub);

        var drop = vm.OpenPath("/music/song.mp3");
        await Task.Delay(50);
        Assert.DoesNotContain("load", bus.Asked); // held until the host is ready
        Assert.DoesNotContain("doctor", bus.Asked);

        starting.SetResult();
        await init;
        await drop;
        Assert.False(vm.IsStarting);
        Assert.Contains("load", bus.Asked);
        Assert.Contains("doctor", bus.Asked); // the sheet fills in once the machine is measured
        Assert.False(vm.Settings.IsChecking);
        Assert.Equal("This machine separates fast enough to play while it splits.", vm.Settings.TierSentence);
    }

    [Fact]
    public async Task A_launch_after_the_first_does_not_open_the_sheet()
    {
        var bus = new ScriptedBus { FirstRunDone = true };
        using var vm = Make(bus);
        await vm.InitializeAsync(Task.CompletedTask);
        Assert.False(vm.Settings.IsOpen);
        Assert.False(vm.IsStarting);
    }
}
