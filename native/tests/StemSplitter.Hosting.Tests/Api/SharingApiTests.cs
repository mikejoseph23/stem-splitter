#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text.Json;
using StemSplitter.Core.Library;
using StemSplitter.Core.LocalApi;
using StemSplitter.Core.Platform;
using StemSplitter.Platform.Mac.Api;

namespace StemSplitter.Hosting.Tests.Api;

/// <summary>What another app hears while the songs aren't shared, after Allow, and after the restart: each row of the table in <c>docs/local-api.md</c>.</summary>
public sealed class SharingApiTests : IDisposable
{
    private const string Status = """{"jsonrpc":"2.0","id":7,"method":"status"}""";
    private const string Approve = """{"jsonrpc":"2.0","id":2,"method":"approve"}""";
    private const string Split = """{"jsonrpc":"2.0","id":3,"method":"split","params":{"song":"9121de8acf83f7a9-htdemucs"}}""";
    private readonly string _temp = Directory.CreateTempSubdirectory("stem-share-api").FullName;
    private readonly Drive _drive = new();
    private ApiReason? _engine;

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    private sealed class Drive : PortableLibraryFiles
    {
        public bool Full { get; set; }
        public override bool SameDrive(string from, string to) => !Full;
        public override long? FreeBytes(string folder) => Full ? 1 : long.MaxValue;
    }

    private string Older => Path.Combine(_temp, "older");
    private string Shared => Path.Combine(_temp, "music", "shared");

    private LibrarySharing Sharing(bool allowed = true)
    {
        string song = Path.Combine(Older, ApiRig.Song);
        if (!Directory.Exists(song))
        {
            Directory.CreateDirectory(Path.Combine(_temp, "music"));
            using var library = new StemLibrary(Older);
            string source = Path.Combine(_temp, "a.mp3");
            File.WriteAllText(source, "a");
            library.CreateTrack(new NewTrack(ApiRig.Song, "A", "htdemucs", CommandRig.Stems, 1000, source, 1000));
            library.ReleaseWriter(ApiRig.Song);
        }
        return new LibrarySharing(LibraryPlace.Choose(Shared, Older, true, _drive), true, allowed, _drive);
    }

    /// <summary>The splitter as the app builds it. While sharing is off it must never open the library or the jobs.</summary>
    private LibrarySongSplitter Songs(LibrarySharing sharing) => new(
        () => throw new InvalidOperationException("the library was opened"), () => throw new InvalidOperationException("the jobs were opened"), () => _engine,
        () => sharing.State switch { SharingState.Off => ApiReason.SharingOff, SharingState.TurnedOn => ApiReason.LibraryMoving, _ => null }, sharing.WhyOff);

    private ApiRig Rig(LibrarySharing sharing, bool allowed)
    {
        var rig = new ApiRig(allowed: allowed, sharing: sharing, songs: Songs(sharing));
        Directory.CreateDirectory(Path.GetDirectoryName(rig.EndpointFolder)!); // the client in these tests looks there
        rig.Server.Start();
        return rig;
    }

    private static JsonElement Error(JsonElement answer) => answer.GetProperty("error");

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // also while the model is still loading
    public async Task Before_the_question_and_after_dont_allow_nothing_is_said_about_sharing(bool starting)
    {
        if (starting) _engine = ApiReason.Starting;
        await using var rig = Rig(Sharing(), allowed: false);
        var client = await rig.Greeted();
        foreach (var call in new[] { Status, Split }) Assert.Equal("not_approved", Error(await client.Call(call)).GetProperty("data").GetProperty("reason").GetString());
        await client.SendLine(Approve);
        await rig.Prompt.Shown();
        Assert.Equal(Shared, rig.Prompt.MovesTo);
        rig.Prompt.Answer(ApprovalAnswer.DontAllow);
        Assert.Equal("denied", (await client.Json()).GetProperty("result").GetProperty("approval").GetString());
        Assert.Equal("not_approved", Error(await client.Call(Status)).GetProperty("data").GetProperty("reason").GetString());
        Assert.False(Directory.Exists(Shared));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task After_allow_every_call_says_library_moving_for_as_long_as_the_restart_waits(bool starting)
    {
        if (starting) _engine = ApiReason.Starting;
        var sharing = Sharing();
        bool busy = true;
        int restarts = 0;
        await using var rig = Rig(sharing, allowed: false);
        using var restart = new SharingRestart(sharing, new Always(), () => busy, rig.Time);
        restart.Attach(_ => restarts++);
        var client = await rig.Greeted();
        await client.SendLine(Approve);
        await rig.Prompt.Shown();
        rig.Prompt.Answer(ApprovalAnswer.Allow);
        Assert.Equal("allowed", (await client.Json()).GetProperty("result").GetProperty("approval").GetString()); // before the restart
        Assert.True(File.Exists(Path.Combine(Shared, "sharing-on")));

        for (int minute = 0; minute < 3; minute++)
        {
            foreach (var call in new[] { Split, Split })
            {
                var error = Error(await client.Call(call));
                Assert.Equal(-32022, error.GetProperty("code").GetInt32());
                Assert.Equal("""{"reason":"library_moving","retry":true}""", error.GetProperty("data").GetRawText());
            }
            var status = (await client.Call(Status)).GetProperty("result");
            Assert.Equal((false, "library_moving", 0), (status.GetProperty("ready").GetBoolean(), status.GetProperty("reason").GetString(), status.GetProperty("queue").GetArrayLength()));
            for (int i = 0; i < 40; i++) rig.Time.Advance(SharingRestart.Look);
        }
        Assert.Equal(0, restarts);
        Assert.Equal("allowed", (await client.Call(Approve)).GetProperty("result").GetProperty("approval").GetString()); // not asked again
        Assert.Equal(1, rig.Prompt.Asked);
        busy = false;
        for (int i = 0; i < 40; i++) rig.Time.Advance(SharingRestart.Look);
        Assert.Equal(1, restarts);
    }

    private sealed class Always : IAppRelauncher
    {
        public Capability Supported => Capability.Yes;
        public void RelaunchAfterExit(IReadOnlyDictionary<string, string?> changes, bool behind = false) { }
    }

    [Fact]
    public async Task Allowed_while_sharing_is_off_says_so_with_what_is_in_the_way_now_and_approve_asks_again()
    {
        await using var rig = Rig(Sharing(), allowed: true);
        var client = await rig.Greeted();
        async Task<string?> Why()
        {
            var error = Error(await client.Call(Split));
            Assert.Equal((-32023, "sharing_off", false), (error.GetProperty("code").GetInt32(), error.GetProperty("data").GetProperty("reason").GetString(), error.GetProperty("data").GetProperty("retry").GetBoolean()));
            var status = (await client.Call(Status)).GetProperty("result");
            Assert.Equal("sharing_off", status.GetProperty("reason").GetString());
            Assert.Equal(error.GetProperty("data").GetProperty("why").GetString(), status.GetProperty("why").GetString());
            return status.GetProperty("why").GetString();
        }
        Assert.Equal("off", await Why());
        _drive.Full = true;
        Assert.Equal("disk_full", await Why());

        // Allow can't turn it on now: the app stays allowed, and hears why. Then there is room again.
        await client.SendLine(Approve);
        await rig.Prompt.Shown();
        rig.Prompt.Answer(ApprovalAnswer.Allow);
        Assert.Equal("allowed", (await client.Json()).GetProperty("result").GetProperty("approval").GetString());
        Assert.Equal("disk_full", await Why());
        Assert.False(Directory.Exists(Shared));
        _drive.Full = false;
        Assert.Equal("off", await Why());

        // No answer takes nothing away.
        await client.SendLine(Approve);
        await rig.Prompt.Shown();
        rig.Prompt.Answer(ApprovalAnswer.NoAnswer);
        Assert.Equal("allowed", (await client.Json()).GetProperty("result").GetProperty("approval").GetString());
        Assert.Equal("off", await Why());
        Assert.False(Directory.Exists(Shared));

        await client.SendLine(Approve);
        await rig.Prompt.Shown();
        rig.Prompt.Answer(ApprovalAnswer.Allow);
        await client.Json();
        Assert.Equal("library_moving", (await client.Call(Status)).GetProperty("result").GetProperty("reason").GetString());
    }

    [Fact]
    public async Task A_build_that_may_not_move_songs_only_allows_and_its_question_says_nothing_about_a_move()
    {
        await using var rig = Rig(Sharing(allowed: false), allowed: false);
        var client = await rig.Greeted();
        await client.SendLine(Approve);
        await rig.Prompt.Shown();
        Assert.Null(rig.Prompt.MovesTo);
        rig.Prompt.Answer(ApprovalAnswer.Allow);
        await client.Json();
        Assert.Equal("sharing_off", (await client.Call(Status)).GetProperty("result").GetProperty("reason").GetString());
        Assert.False(Directory.Exists(Shared));
    }

    [Fact]
    public async Task While_sharing_is_off_the_endpoint_file_waits_for_a_folder_another_app_makes()
    {
        string library = Path.Combine(_temp, "library"), file = Path.Combine(library, ".api", "endpoint.json");
        var transport = new LoopbackTransport(Path.Combine(library, ".api"), (_, _) => new CallerVerdict(ApiRig.Pmo), Capability.Yes, makesLibrary: false);
        await using var rig = new ApiRig();
        await using (var server = new StemSplitter.Hosting.Api.LocalApiServer(transport, rig.Songs, new ApprovalDesk(rig.Apps, rig.Prompt), "2.2.0"))
        {
            server.Announce(); // not listening yet
            server.Start();
            Assert.True(server.Status.Supported);
            server.Announce();
            Assert.False(Directory.Exists(library));

            Directory.CreateDirectory(library); // the other app ran, and opens stem-splitter://start
            server.Announce();
            string first = File.ReadAllText(file);
            server.Announce(); // again changes nothing
            Assert.Equal(first, File.ReadAllText(file));
            Assert.Equal(new[] { ".api" }, Directory.GetFileSystemEntries(library).Select(Path.GetFileName));
        }
        Assert.False(File.Exists(file));
    }
}
