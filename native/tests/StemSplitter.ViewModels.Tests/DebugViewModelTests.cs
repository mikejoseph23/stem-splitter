using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Library;
using StemSplitter.Core.Platform;
using StemSplitter.ViewModels.State;

namespace StemSplitter.ViewModels.Tests;

/// <summary>The Debug menu: who sees it, the demo mode's restart, and the two demos as commands.</summary>
public class DebugViewModelTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("ssdbg").FullName;
    private readonly RecordingBus _bus = new();
    private readonly StubFeed _feed = new();
    private readonly FakeRelauncher _relauncher = new();
    private readonly List<string> _errors = [];

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    private DebugViewModel Make(bool developer = true, bool mac = true, bool demo = true, string? song = "/songs/practice.m4a")
    {
        var library = new StemLibrary(_temp);
        return new DebugViewModel(_bus, _feed, new DebugOptions(developer, mac, demo, _relauncher, demo ? new DemoSong(song, library) : null), _errors.Add);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)] // never on Windows or Linux
    public void Only_developers_on_a_Mac_see_the_menu(bool developer, bool mac, bool visible) =>
        Assert.Equal(visible, Make(developer, mac).IsVisible);

    [Fact]
    public void Switching_the_demo_on_restarts_with_STEM_DEMO_set_and_off_restarts_without_it()
    {
        var off = Make(demo: false);
        int quits = 0;
        off.QuitRequested += () => quits++;
        Assert.False(off.RunLiveDemoCommand.CanExecute(null)); // the demos need the demo mode's seams
        off.ToggleDemo();
        Assert.Equal("1", _relauncher.Changes!["STEM_DEMO"]);
        Assert.Equal(1, quits);

        var on = Make(demo: true);
        on.ToggleDemo();
        Assert.True(_relauncher.Changes!.ContainsKey("STEM_DEMO"));
        Assert.Null(_relauncher.Changes["STEM_DEMO"]);
    }

    [Fact]
    public void A_build_that_cannot_restart_says_why_and_does_not_quit()
    {
        _relauncher.Supported = Capability.No("Not a bundle.");
        var vm = Make();
        bool quit = false;
        vm.QuitRequested += () => quit = true;
        vm.ToggleDemo();
        Assert.False(quit);
        Assert.Equal(["Not a bundle."], _errors);
    }

    [Fact]
    public async Task The_live_demo_ends_a_running_session_then_captures_the_featured_app()
    {
        _feed.Current = PlayerSnapshot.Empty with { Live = new LiveSnapshot("Safari", 8.5, false) };
        await Make().RunLiveDemo();
        Assert.Equal(["capture.stop", "capture.start"], _bus.Ran.Select(r => r.Name));
        Assert.Equal("com.google.Chrome", _bus.Ran[1].Args.GetProperty("id").GetString());
        Assert.Equal("app", _bus.Ran[1].Args.GetProperty("kind").GetString());
    }

    [Fact]
    public async Task The_file_demo_opens_the_demo_song_and_plays_it()
    {
        await Make().RunFileDemo();
        Assert.Equal(["load", "play"], _bus.Ran.Select(r => r.Name));
        Assert.Equal("/songs/practice.m4a", _bus.Ran[0].Args.GetProperty("path").GetString());
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task Without_a_song_the_file_demo_says_so()
    {
        await Make(song: null).RunFileDemo(); // an empty library and no STEM_DEMO_AUDIO
        Assert.Empty(_bus.Ran);
        Assert.Single(_errors);
    }

    private sealed class RecordingBus : ICommandBus
    {
        public List<(string Name, JsonElement Args)> Ran { get; } = [];
        public IReadOnlyList<CommandSpec> Catalog { get; } = [];
        public Task<JsonElement> ExecuteAsync(string name, JsonElement args, IProgress<CommandProgress>? progress, CancellationToken ct)
        {
            Ran.Add((name, args.Clone()));
            return Task.FromResult(JsonSerializer.SerializeToElement(new { }));
        }
    }

    private sealed class StubFeed : IPlayerStateFeed
    {
        public PlayerSnapshot Current { get; set; } = PlayerSnapshot.Empty;
        public event Action<PlayerSnapshot>? Changed { add { } remove { } }
        public void ReadLevels(Span<float> stemPeaks, out float monitorPeak, out float masterPeak) { stemPeaks.Clear(); monitorPeak = 0; masterPeak = 0; }
    }

    private sealed class FakeRelauncher : IAppRelauncher
    {
        public Capability Supported { get; set; } = Capability.Yes;
        public IReadOnlyDictionary<string, string?>? Changes { get; private set; }
        public void RelaunchAfterExit(IReadOnlyDictionary<string, string?> changes, bool behind = false) => Changes = changes;
    }
}
