#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Platform;
using StemSplitter.ViewModels.Commands;

namespace StemSplitter.ViewModels.Tests;

/// <summary>"Share songs with Play Music Online" in Settings: every state, and that nothing but the last button changes anything.</summary>
public class SharingTests
{
    private const long Size = 13_314_398_618; // 12.4 GB

    private sealed class Bus : ICommandBus
    {
        public SharingInfo Now { get; set; } = new("off", "/Volumes/M/Shared Song Library", 34, Size);
        public string? Problem { get; set; }
        public List<string> Asked { get; } = [];
        public IReadOnlyList<CommandSpec> Catalog { get; } = [];

        public Task<JsonElement> ExecuteAsync(string name, JsonElement args, IProgress<CommandProgress>? progress, CancellationToken ct)
        {
            bool Has(string word) => args.ValueKind == JsonValueKind.Object && args.TryGetProperty(word, out var v) && v.GetBoolean();
            string did = Has("accept") ? "accept" : Has("check") ? "check" : "look";
            Asked.Add(did);
            if (did != "look" && Problem is not null) return Task.FromResult(CommandJson.Error(Problem));
            if (did == "accept") Now = new SharingInfo("turned_on", Now.Folder, Restarts: true);
            return Task.FromResult(JsonSerializer.SerializeToElement(Now, BusClient.Json));
        }
    }

    private static SharingViewModel New(Bus bus, PlatformKind os = PlatformKind.MacOS) => new(new BusClient(bus), e => Assert.Fail(e), os);

    [Fact]
    public async Task Turn_on_asks_first_and_only_move_and_restart_accepts()
    {
        var bus = new Bus();
        var vm = New(bus);
        Assert.False(vm.IsShown); // nothing before it is known
        await vm.Open();
        Assert.True(vm.IsShown && vm.ShowsTurnOn);
        Assert.Contains("live sessions. They are the only copy", vm.Body);

        await vm.TurnOnCommand.ExecuteAsync(null);
        Assert.True(vm.IsAsking);
        Assert.False(vm.ShowsTurnOn);
        Assert.Equal("Move 34 songs (12.4 GB) and share them from now on? Stem Splitter restarts for this. You can't turn it off again.", vm.Question);
        Assert.True(vm.TakeBack());
        Assert.False(vm.TakeBack()); // the next Esc closes Settings
        await vm.ConfirmCommand.ExecuteAsync(null); // no question, no yes
        Assert.DoesNotContain("accept", bus.Asked);

        await vm.TurnOnCommand.ExecuteAsync(null);
        await vm.ConfirmCommand.ExecuteAsync(null);
        Assert.Equal((true, false, false), (vm.IsOn, vm.IsInUse, vm.IsAsking));
        Assert.StartsWith("Stem Splitter restarts and moves your songs as soon as", vm.Notice);
        Assert.Equal("", vm.Body);
        bus.Now = bus.Now with { Restarts = false };
        await vm.Refresh();
        Assert.StartsWith("Quit Stem Splitter and open it again.", vm.Notice);
    }

    [Fact]
    public async Task A_problem_shows_before_the_question_with_Try_again()
    {
        var bus = new Bus { Problem = "Stem Splitter can't write to this folder. Check its permissions." };
        var vm = New(bus);
        await vm.Open();
        await vm.TurnOnCommand.ExecuteAsync(null);
        Assert.Equal((bus.Problem, "Try again", false), (vm.Notice, vm.TurnOnText, vm.IsAsking));
        bus.Problem = null;
        await vm.TurnOnCommand.ExecuteAsync(null);
        Assert.Equal((null, true), (vm.Notice, vm.IsAsking));
        bus.Problem = "The drive filled up."; // between the question and the answer
        await vm.ConfirmCommand.ExecuteAsync(null);
        Assert.Equal((bus.Problem, false, true), (vm.Notice, vm.IsAsking, vm.ShowsTurnOn));
        await vm.Open();
        Assert.Null(vm.Notice); // forgotten when Settings opens again
    }

    [Fact]
    public async Task The_move_is_shown_song_by_song_and_spoken_at_its_start_and_end()
    {
        var bus = new Bus { Now = new SharingInfo("on", "/m/lib", MoveTotal: 34, MoveDone: 11, Moving: true) };
        var vm = New(bus);
        var spoken = new List<string>();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.SpokenMove)) spoken.Add(vm.SpokenMove); };
        await vm.Open();
        bus.Now = bus.Now with { MoveDone = 12 };
        await vm.Refresh();
        Assert.Equal("Moving your songs: 12 of 34. You can keep working. Each song appears when it is complete.", vm.MoveText);
        Assert.Equal(12 / 34.0, vm.MoveFraction);
        bus.Now = bus.Now with { MoveDone = 34, Moving = false };
        await vm.Refresh();
        Assert.Equal(["Moving your songs: 11 of 34. You can keep working. Each song appears when it is complete.", "Your songs are in /m/lib. This can't be turned off."], spoken);
        bus.Now = bus.Now with { MoveDone = 33, Waiting = 1 };
        await vm.Refresh();
        Assert.Equal("1 song is still in use and moves later.", vm.Notice);
    }

    [Fact]
    public async Task Windows_says_nothing_about_live_sessions_Linux_shows_nothing_and_a_named_folder_only_its_path()
    {
        var bus = new Bus { Now = new SharingInfo("off", @"C:\Users\Alex\AppData\Local\Shared Song Library") };
        var windows = New(bus, PlatformKind.Windows);
        await windows.Open();
        Assert.Equal(@"Moves your split songs and live sessions to C:\Users\Alex\AppData\Local\Shared Song Library, where both apps can use them. Your own music files stay where they are.", windows.Body);
        Assert.Equal("Show in File Explorer", windows.ShowFolderText);
        Assert.StartsWith("Share songs from now on?", windows.Question); // there are none yet

        bus.Now = new SharingInfo("unsupported", "/x");
        var linux = New(bus, PlatformKind.Linux);
        await linux.Open();
        Assert.False(linux.IsShown);

        bus.Now = new SharingInfo("folder_named", "/tmp/try-out/library");
        var named = New(bus);
        await named.Open();
        Assert.Equal((true, true, false, "/tmp/try-out/library"), (named.IsShown, named.IsFolderNamed, named.ShowsTurnOn, named.Folder));
    }
}
