#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Library;
using StemSplitter.Core.LocalApi;
using StemSplitter.Platform.Mac.Api;
using StemSplitter.Platform.Windows.Api;

namespace StemSplitter.Hosting.Tests;

/// <summary>Keeping a song, what the list says about it, and the apps that may ask for splits, over the real host.</summary>
public class KeepAndAppsCommandTests
{
    private static readonly ApiCaller Pmo = new(ApiCaller.MacId, "TEAM", ApiCaller.PlayMusicOnline);

    [Fact]
    public async Task Keep_counts_a_song_among_the_kept_ones_and_off_gives_it_back()
    {
        await using var rig = await CommandRig.StartAsync();
        var song = rig.MakeTrack("one");
        rig.MakeTrack("two");
        var before = (await rig.Ok<LibraryListResult>("library.list")).Space!;
        Assert.Equal(0, before.KeptBytes);
        Assert.Equal(20L << 30, before.MaxBytes);

        Assert.True((await rig.Ok<KeepResult>("library.keep", new { id = song.Id })).Kept); // on when left out
        var list = await rig.Ok<LibraryListResult>("library.list");
        Assert.True(list.Tracks.Single(t => t.Id == song.Id).Kept);
        Assert.False(list.Tracks.Single(t => t.Id != song.Id).Kept);
        Assert.True(list.Space!.KeptBytes > 0 && list.Space.OtherBytes > 0);
        Assert.True((await rig.Ok<LibraryInfoResult>("library.info", new { id = song.Id })).Track.Kept);

        Assert.False((await rig.Ok<KeepResult>("library.keep", new { id = song.Id, on = false })).Kept);
        Assert.Equal(0, (await rig.Ok<LibraryListResult>("library.list")).Space!.KeptBytes);
        Assert.Contains("library list", await rig.Fail("library.keep", new { id = "0000000000000000-htdemucs" }));
    }

    [Fact]
    public async Task Every_listed_song_has_the_size_the_totals_count()
    {
        await using var rig = await CommandRig.StartAsync();
        string[] ids = [rig.MakeTrack("one").Id, rig.MakeTrack("two").Id];
        using (var sparse = File.OpenWrite(Path.Combine(rig.App.Library.Root, ids[0], "source.wav"))) sparse.SetLength(3L << 30); // lengths count, not blocks
        await rig.Ok<KeepResult>("library.keep", new { id = ids[0] });
        var list = await rig.Ok<LibraryListResult>("library.list");
        var bytes = list.Tracks.ToDictionary(t => t.Id, t => t.Bytes);
        Assert.Equal(list.Space!.KeptBytes, bytes[ids[0]]);
        Assert.Equal(list.Space.OtherBytes, bytes[ids[1]]);
        Assert.True(bytes[ids[0]] >= 3L << 30 && bytes[ids[1]] > 0);
    }

    [Fact]
    public async Task A_live_session_stays_kept()
    {
        await using var rig = await CommandRig.StartAsync();
        const string id = "live5c0a77e2b913-htdemucs";
        string source = Path.Combine(rig.Temp, "song.bin");
        File.WriteAllText(source, "x");
        rig.App.Library.CreateTrack(new NewTrack(id, "Live", "htdemucs", CommandRig.Stems, 1000, source, 1000));
        Assert.Contains("always kept", await rig.Fail("library.keep", new { id, on = false }));
    }

    [Fact]
    public async Task A_song_belongs_to_both_apps_when_the_other_one_added_it_or_worked_on_it_or_is_allowed()
    {
        string temp = Directory.CreateTempSubdirectory("ssk").FullName;
        try
        {
            await using var app = AppHost.Create(HostOptions.ForTests(temp) with { LibraryRoot = null, SharedLibraryRoot = Path.Combine(temp, "shared") });
            await app.StartAsync();
            var library = app.Library;
            Assert.True(library.IsShared);
            string[] ids = ["aaaaaaaaaaaaaaaa-htdemucs", "bbbbbbbbbbbbbbbb-htdemucs", "cccccccccccccccc-htdemucs"];
            string source = Path.Combine(temp, "song.bin");
            File.WriteAllText(source, "x");
            foreach (string id in ids) library.CreateTrack(new NewTrack(id, id, "htdemucs", CommandRig.Stems, 1000, source, 1000));
            string songs = Path.GetDirectoryName(Path.GetDirectoryName(Directory.GetFiles(temp, "song.json", SearchOption.AllDirectories)[0]))!;
            string added = Path.Combine(songs, ids[1], "song.json");
            File.WriteAllText(added, File.ReadAllText(added).Replace("\"stem-splitter\"", "\"pmo\"", StringComparison.Ordinal));
            string mixes = Path.Combine(songs, ids[2], "mixes");
            Directory.CreateDirectory(mixes);
            File.WriteAllText(Path.Combine(mixes, "one.json"), "{}");

            async Task<LibraryListResult> List() => (LibraryListResult)System.Text.Json.JsonSerializer.Deserialize(
                await app.Commands.ExecuteAsync("library.list", default, null, default), typeof(LibraryListResult), Core.Commands.CommandJson.Options)!;
            var tracks = (await List()).Tracks.ToDictionary(t => t.Id);
            Assert.Equal((false, false), (tracks[ids[0]].Shared, tracks[ids[0]].OwnWork));
            Assert.Equal((true, false), (tracks[ids[1]].Shared, tracks[ids[1]].OwnWork));
            Assert.Equal((true, true), (tracks[ids[2]].Shared, tracks[ids[2]].OwnWork));

            app.Host.Get<ApprovedApps>().Answer(Pmo, true);
            Assert.All((await List()).Tracks, t => Assert.True(t.Shared));
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    [Fact]
    public async Task Apps_lists_the_allowed_ones_and_remove_makes_them_ask_again()
    {
        await using var rig = await CommandRig.StartAsync();
        var apps = rig.App.Host.Get<ApprovedApps>();
        int changes = 0;
        apps.Changed += () => changes++;
        apps.Answer(Pmo, true);
        apps.Answer(Pmo with { Id = "refused" }, false);
        var listed = Assert.Single((await rig.Ok<AppsListResult>("apps.list")).Apps);
        Assert.Equal((Pmo.Id, "Play Music Online"), (listed.Id, listed.Name));

        Assert.Contains("apps list", await rig.Fail("apps.remove", new { id = "refused" }));
        await rig.Ok<AppsRemoveResult>("apps.remove", new { id = Pmo.Id });
        Assert.Equal(ApprovalState.Needed, apps.StateOf(Pmo));
        Assert.Empty((await rig.Ok<AppsListResult>("apps.list")).Apps);
        Assert.Equal(3, changes);
    }

    [Fact]
    public void An_app_is_called_the_same_in_the_question_and_in_Settings()
    {
        var known = new List<ApiCaller> { MacCallerRule.PlayMusicOnline.Caller, MacCallerRule.Development.Caller, WindowsCallerRules.PlayMusicOnline.Caller };
        Assert.All(known, c => Assert.Equal(c.Name, ApiCaller.NameOf(c.Id, c.Signer)));
        Assert.Equal(ApiCaller.PlayMusicOnlineDevelopment, ApiCaller.NameOf(ApiCaller.WindowsId, ApiCaller.WindowsDevelopmentSigner));
        Assert.Equal("somebody.else", ApiCaller.NameOf("somebody.else", "x"));
    }
}
