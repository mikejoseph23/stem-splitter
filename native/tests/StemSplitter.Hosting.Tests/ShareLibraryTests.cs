#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Library;
using StemSplitter.Core.Platform;
using StemSplitter.Platform;

namespace StemSplitter.Hosting.Tests;

/// <summary>
/// The rule of sharing, seen from the whole app on each system: it makes no shared folder and moves nothing unless the person said so.
/// The app gets a made-up home folder, so both usual folders are temporary.
/// </summary>
public sealed class ShareLibraryTests : IDisposable
{
    private const string Id = "0123456789abcdef-htdemucs";
    private readonly string _home = Directory.CreateTempSubdirectory("ssh").FullName;

    public void Dispose() => Directory.Delete(_home, recursive: true);

    /// <summary>Windows folders only on Windows: elsewhere a backslash is part of a name.</summary>
    public static TheoryData<PlatformKind> Systems =>
        OperatingSystem.IsWindows() ? [PlatformKind.Windows] : [PlatformKind.MacOS, PlatformKind.Linux];

    private AppPathsEnvironment Environment(PlatformKind os, bool release = true) => new(os, _home, name => name switch
    {
        BuildSettings.MoveLibraryVariable => release ? "1" : null, // the same permission a release build has
        "LOCALAPPDATA" when os == PlatformKind.Windows => Path.Combine(_home, "AppData", "Local"),
        "USERPROFILE" when os == PlatformKind.Windows => _home,
        _ => null,
    }, "501");

    private HostOptions Options(PlatformKind os, bool release = true, bool moves = true) => new()
    {
        UseFakes = true, MovesSongs = moves, Platform = os, Environment = Environment(os, release),
    };

    private string MakeSong(PlatformKind os)
    {
        var paths = new AppPaths(Environment(os));
        using var library = new StemLibrary(paths.LibraryRoot);
        string source = Path.Combine(_home, "a.mp3");
        File.WriteAllText(source, "a");
        library.CreateTrack(new NewTrack(Id, "A", "htdemucs", CommandRig.Stems, 1000, source, 1000));
        library.WriteChunk(Id, 0, new float[4 * 2 * 1000]);
        library.ReleaseWriter(Id);
        return paths.SharedLibraryRoot!;
    }

    private static async Task<JsonElement> Run(AppHost app, object? args = null) =>
        await app.Commands.ExecuteAsync("library.share", JsonSerializer.SerializeToElement(args ?? new { }, CommandJson.Options), null, default);

    private static string? Word(JsonElement result, string name) => result.TryGetProperty(name, out var value) ? value.GetString() : null;

    [Theory]
    [MemberData(nameof(Systems))]
    public async Task Starting_using_and_closing_the_app_makes_no_shared_folder_and_moves_nothing(PlatformKind os)
    {
        string shared = MakeSong(os);
        for (int start = 0; start < 2; start++) // the second start is no different
        {
            await using var app = AppHost.Create(Options(os));
            await app.StartAsync();
            await app.Host.Get<LibraryMover>().Finished;
            Assert.Equal(new[] { Id }, app.Library.List().Select(t => t.Id));
            Assert.Equal(os == PlatformKind.Linux ? "unsupported" : "off", Word(await Run(app), "status"));
            await Run(app, new { check = true });
            await app.StopAsync();
        }
        Assert.False(Directory.Exists(shared));
        Assert.True(Directory.Exists(Path.Combine(new AppPaths(Environment(os)).LibraryRoot, Id)));
    }

    [Theory]
    [MemberData(nameof(Systems))]
    public async Task Turned_on_the_songs_move_at_the_next_start_except_on_Linux(PlatformKind os)
    {
        string shared = MakeSong(os);
        await using (var app = AppHost.Create(Options(os)))
        {
            await app.StartAsync();
            var answer = await Run(app, new { accept = true });
            if (os == PlatformKind.Linux)
            {
                Assert.NotNull(CommandJson.ErrorCodeOf(answer));
                Assert.False(Directory.Exists(shared));
                return;
            }
            Assert.Equal("turned_on", Word(answer, "status"));
            Assert.Equal(new[] { Id }, app.Library.List().Select(t => t.Id)); // this run goes on as before
            Assert.False(Directory.Exists(Path.Combine(shared, "songs", Id)));
        }
        await using var next = AppHost.Create(Options(os));
        await next.StartAsync();
        await next.Host.Get<LibraryMover>().Finished;
        Assert.True(File.Exists(Path.Combine(shared, "songs", Id, "stems.i16")));
        var on = await Run(next, new { accept = true }); // again changes nothing
        Assert.Equal(("on", Path.GetFullPath(shared)), (Word(on, "status"), Path.GetFullPath(Word(on, "folder")!)));
        Assert.Equal(new[] { Id }, next.Library.List().Select(t => t.Id));
    }

    [Fact]
    public async Task A_build_from_source_refuses_to_turn_it_on()
    {
        var os = OperatingSystem.IsWindows() ? PlatformKind.Windows : PlatformKind.MacOS;
        string shared = MakeSong(os);
        await using var app = AppHost.Create(Options(os, release: false));
        await app.StartAsync();
        Assert.Contains(BuildSettings.MoveLibraryVariable, (await Run(app, new { accept = true })).GetRawText());
        Assert.False(Directory.Exists(shared));
    }

    [Fact]
    public async Task Work_that_must_not_be_interrupted_holds_the_restart_back()
    {
        await using var rig = await CommandRig.StartAsync();
        var bus = rig.App.Host.Get<LocalCommandBus>();
        Assert.False(bus.IsWorking);
        string id = rig.MakeTrack("one").Id;
        bool seen = false;
        var export = bus.ExecuteAsync("export", JsonSerializer.SerializeToElement(new { id, output_dir = Path.Combine(rig.Temp, "out") }, CommandJson.Options),
            new Seen(() => seen |= bus.IsWorking), default);
        seen |= bus.IsWorking;
        await export;
        Assert.True(seen);
        Assert.False(bus.IsWorking);
    }

    private sealed class Seen(Action look) : IProgress<CommandProgress> { public void Report(CommandProgress value) => look(); }
}
