#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Commands;
using StemSplitter.Core.Library;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Tempo;
using StemSplitter.Platform;

namespace StemSplitter.Hosting.Tests;

/// <summary>
/// Which program moves the songs of older versions, seen from a whole host. The host gets a made-up home folder and
/// environment, so both usual folders are temporary ones.
/// </summary>
public sealed class MoveLibraryTests : IDisposable
{
    private const string Id = "0123456789abcdef-htdemucs";
    private readonly string _home = Directory.CreateTempSubdirectory("ssm").FullName;

    public void Dispose() => Directory.Delete(_home, recursive: true);

    private string Older => Path.Combine(_home, "Library", "Caches", "stem-splitter");
    private string Shared => Path.Combine(_home, "Music", "Shared Song Library");

    private HostOptions Options(bool moves = true, string? allowed = "1", string? variable = null) => new()
    {
        UseFakes = true,
        MovesSongs = moves,
        Platform = PlatformKind.MacOS,
        Environment = new AppPathsEnvironment(PlatformKind.MacOS, _home,
            n => n == BuildSettings.MoveLibraryVariable ? allowed : n == variable ? Path.Combine(_home, "named") : null, "501"),
    };

    private void MakeSong(string id = Id)
    {
        using var library = new StemLibrary(Older);
        string source = Path.Combine(_home, id + ".mp3");
        File.WriteAllText(source, id);
        library.CreateTrack(new NewTrack(id, id, "htdemucs", CommandRig.Stems, 2000, source, 1000));
        foreach (int i in new[] { 0, 1 }) library.WriteChunk(id, i, new float[4 * 2 * 1000]);
        library.ReleaseWriter(id);
    }

    [Fact]
    public async Task The_app_moves_the_songs_at_its_start_and_their_tempos_and_loops_stay()
    {
        MakeSong();
        TurnOn();
        await using var app = AppHost.Create(Options());
        app.Settings.SetTrackTempo(Id, new TrackTempo(Bpm: 93));
        app.Settings.SetTrackTempo("gone-htdemucs", new TrackTempo(Bpm: 80));
        Assert.True(Directory.Exists(Path.Combine(Older, Id))); // building a host moves nothing

        await app.StartAsync();
        await app.Host.Get<LibraryMover>().Finished;
        Assert.Equal((Path.GetFullPath(Shared), true), (Path.GetFullPath(app.Host.Get<IAppPaths>().LibraryRoot), app.Host.Get<IAppPaths>().LibraryIsShared));
        Assert.Equal(new[] { Id }, app.Library.List().Select(t => t.Id));
        Assert.True(File.Exists(Path.Combine(Shared, "songs", Id, "stems.i16")));
        Assert.False(Directory.Exists(Path.Combine(Older, Id)));
        // The player drops the tempo of the song that is gone on its own thread, some time after the start.
        for (var limit = DateTime.UtcNow.AddSeconds(10); app.Settings.TrackTempoIds().Count > 1 && DateTime.UtcNow < limit;) await Task.Delay(20);
        Assert.Equal(new[] { Id }, app.Settings.TrackTempoIds());
    }

    /// <summary>What <c>library.share --accept</c>, Settings and Allow leave behind.</summary>
    private void TurnOn()
    {
        Directory.CreateDirectory(Shared);
        File.WriteAllBytes(Path.Combine(Shared, "sharing-on"), []);
    }

    [Theory]
    [InlineData(false, "1", null)] // a single command, the MCP server
    [InlineData(true, null, null)] // a build from source
    [InlineData(true, "1", "STEM_CACHE_DIR")]
    [InlineData(true, "1", "STEM_LIBRARY_DIR")]
    public async Task Anything_else_leaves_them_and_hides_none(bool moves, string? allowed, string? variable)
    {
        MakeSong();
        TurnOn();
        await using var app = AppHost.Create(Options(moves, allowed, variable));
        await app.StartAsync();
        await app.Host.Get<LibraryMover>().Finished;
        Assert.True(Directory.Exists(Path.Combine(Older, Id)));
        Assert.Equal(new[] { "sharing-on" }, Directory.GetFileSystemEntries(Shared).Select(Path.GetFileName));
        Assert.Equal(variable is null ? 1 : 0, app.Library.List().Count);
        Assert.Equal(variable is null ? Older : Path.Combine(_home, "named"), app.Library.Root);
    }

    [Fact]
    public async Task An_app_with_only_its_data_folder_named_leaves_the_real_libraries_alone()
    {
        MakeSong();
        await using var app = AppHost.Create(Options(variable: "STEM_DATA_DIR"));
        await app.StartAsync();
        Assert.Empty(app.Library.List());
        Assert.Equal(Path.Combine(_home, "named", "library"), Path.GetFullPath(app.Library.Root));
        Assert.True(Directory.Exists(Path.Combine(Older, Id)));
        Assert.False(Directory.Exists(Shared));
    }

    [Fact]
    public void Only_the_window_app_and_the_headless_host_are_movers()
    {
        Assert.True(HostOptions.App.MovesSongs);
        Assert.False(HostOptions.Production.MovesSongs);
    }

    [Fact]
    public async Task A_song_that_cannot_be_moved_yet_does_not_hold_up_the_start_and_keeps_its_tempo()
    {
        MakeSong();
        TurnOn();
        using var other = new StemLibrary(Older);
        Assert.True(other.AcquireWriter(Id));
        await using var app = AppHost.Create(Options());
        app.Settings.SetTrackTempo(Id, new TrackTempo(Bpm: 93));
        await app.StartAsync();
        Assert.True(app.IsRunning);
        Assert.Empty(app.Library.List());
        Assert.Equal(new[] { Id }, app.Settings.TrackTempoIds());
        await app.StopAsync(); // doesn't wait for the next try either
        Assert.True(Directory.Exists(Path.Combine(Older, Id)));
    }

    [Fact]
    public async Task Songs_that_could_not_be_moved_are_mentioned_with_the_list()
    {
        MakeSong();
        const string problem = "Not enough room.";
        using var library = new StemLibrary(Older, new StemLibraryOptions { PlaceProblem = problem });
        var result = await new Core.Commands.Handlers.LibraryListHandler(library).HandleAsync(default, new CommandContext(null, CancellationToken.None));
        Assert.Contains(problem, System.Text.Json.JsonSerializer.Serialize(result, CommandJson.Options));
    }
}
