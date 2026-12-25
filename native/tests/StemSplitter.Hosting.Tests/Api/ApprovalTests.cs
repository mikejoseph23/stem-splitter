#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text.Json;
using System.Text.Json.Nodes;
using StemSplitter.Core.LocalApi;

namespace StemSplitter.Hosting.Tests.Api;

/// <summary>The approval question and where its answer is kept.</summary>
public class ApprovalTests
{
    private const string Approve = """{"jsonrpc":"2.0","id":2,"method":"approve"}""";

    private static string? Approval(JsonElement answer) => answer.GetProperty("result").GetProperty("approval").GetString();

    [Fact]
    public async Task Allow_is_stored_for_the_app_and_answers_at_once_the_next_time()
    {
        await using var rig = ApiRig.Started(allowed: false);
        var client = await rig.Greeted();
        await client.SendLine(Approve);
        await rig.Prompt.Shown();
        Assert.Equal("Play Music Online", rig.Prompt.About!.Name); // ours, not what the message said
        rig.Prompt.Answer(ApprovalAnswer.Allow);
        Assert.Equal("""{"jsonrpc":"2.0","id":2,"result":{"approval":"allowed"}}""", await client.Line());
        Assert.Equal("allowed", Approval(await client.Call(Approve)));
        Assert.Equal(1, rig.Prompt.Asked);
        var stored = Assert.Single(rig.Apps.All());
        Assert.Equal((ApiRig.Pmo.Id, ApiRig.Pmo.Signer, true), (stored.Id, stored.Signer, stored.Allowed));
        Assert.Contains("com.playmusiconline.PlayMusicOnline", File.ReadAllText(rig.Settings.FilePath)); // written, not waiting
    }

    [Fact]
    public async Task Dont_allow_is_stored_and_asking_again_asks_again()
    {
        await using var rig = ApiRig.Started(allowed: false);
        var client = await rig.Greeted();
        await client.SendLine(Approve);
        await rig.Prompt.Shown();
        rig.Prompt.Answer(ApprovalAnswer.DontAllow);
        Assert.Equal("denied", Approval(await client.Json()));
        Assert.Equal("denied", Approval(await client.Call(ApiClient.HelloLine)));
        await client.SendLine(Approve);
        await rig.Prompt.Shown();
        rig.Prompt.Answer(ApprovalAnswer.Allow);
        Assert.Equal("allowed", Approval(await client.Json()));
    }

    [Fact]
    public async Task Nobody_answering_for_sixty_seconds_closes_the_question()
    {
        await using var rig = ApiRig.Started(allowed: false);
        var client = await rig.Greeted();
        await client.SendLine(Approve);
        await rig.Prompt.Shown();
        rig.Time.Advance(TimeSpan.FromSeconds(59));
        await client.Nothing();
        rig.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("needed", Approval(await client.Json()));
        await ApiRig.Until(() => rig.Prompt.Open == 0, "the question is closed");
        rig.Prompt.Answer(ApprovalAnswer.Allow); // too late
        Assert.Equal("needed", Approval(await client.Call(ApiClient.HelloLine)));
        Assert.Empty(rig.Apps.All());
    }

    [Fact]
    public async Task A_second_approve_waits_for_the_same_answer_also_from_another_connection()
    {
        await using var rig = ApiRig.Started(allowed: false);
        var first = await rig.Greeted();
        var second = await rig.Greeted();
        await first.SendLine(Approve + "\n" + Approve);
        await rig.Prompt.Shown();
        await second.SendLine(Approve);
        await second.Nothing();
        first.Dispose(); // the question stays, somebody is still waiting
        await second.Nothing();
        Assert.Equal(1, rig.Prompt.Open);
        rig.Prompt.Answer(ApprovalAnswer.Allow);
        Assert.Equal("allowed", Approval(await second.Json()));
        Assert.Equal(1, rig.Prompt.Asked);
    }

    [Fact]
    public async Task The_question_closes_with_the_connection()
    {
        await using var rig = ApiRig.Started(allowed: false);
        var client = await rig.Greeted();
        await client.SendLine(Approve);
        await rig.Prompt.Shown();
        client.Dispose();
        await ApiRig.Until(() => rig.Prompt.Open == 0, "the question is closed");
        Assert.Empty(rig.Apps.All());
    }

    [Fact]
    public async Task Two_apps_are_asked_about_one_after_the_other_and_stored_apart()
    {
        await using var rig = ApiRig.Started(allowed: false);
        var released = await rig.Greeted();
        rig.Identify = () => new CallerVerdict(ApiRig.PmoDev);
        var development = await rig.Greeted();
        await released.SendLine(Approve);
        await rig.Prompt.Shown();
        await development.SendLine(Approve);
        await development.Nothing();
        rig.Prompt.Answer(ApprovalAnswer.Allow);
        Assert.Equal("allowed", Approval(await released.Json()));
        await rig.Prompt.Shown();
        Assert.Equal(ApiRig.PmoDev, rig.Prompt.About);
        rig.Prompt.Answer(ApprovalAnswer.DontAllow);
        Assert.Equal("denied", Approval(await development.Json()));
        Assert.Equal(1, rig.Prompt.MostAtOnce);
        Assert.Equal("allowed", Approval(await released.Call(ApiClient.HelloLine)));
    }

    [Fact]
    public async Task While_the_user_thinks_other_calls_are_answered()
    {
        await using var rig = ApiRig.Started(allowed: false);
        var client = await rig.Greeted();
        await client.SendLine(Approve);
        await rig.Prompt.Shown();
        var answer = await client.Call("""{"jsonrpc":"2.0","id":3,"method":"status"}""");
        Assert.Equal("not_approved", answer.GetProperty("error").GetProperty("data").GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Until_there_is_a_question_to_show_the_answer_is_no_and_nothing_is_stored()
    {
        await using var rig = ApiRig.Started(new NoApprovalPrompt(), allowed: false);
        var client = await rig.Greeted();
        Assert.Equal("denied", Approval(await client.Call(Approve)));
        Assert.Empty(rig.Apps.All());
    }

    [Fact]
    public async Task An_answer_that_cant_be_saved_does_not_count()
    {
        await using var rig = ApiRig.Started(allowed: false);
        Directory.CreateDirectory(Path.GetDirectoryName(rig.Settings.FilePath)!);
        File.WriteAllText(rig.Settings.FilePath, "this is not JSON");
        var client = await rig.Greeted();
        await client.SendLine(Approve);
        await rig.Prompt.Shown();
        rig.Prompt.Answer(ApprovalAnswer.Allow);
        Assert.Equal("needed", Approval(await client.Json()));
        Assert.Equal("this is not JSON", File.ReadAllText(rig.Settings.FilePath));
    }

    [Fact]
    public async Task Entries_that_make_no_sense_allow_nothing_and_are_kept()
    {
        await using var rig = new ApiRig(allowed: false);
        const string id = "com.playmusiconline.PlayMusicOnline", team = "UU626VCLYW";
        void Set(string json) => rig.Settings.WriteNow(ApprovedApps.SettingsKey, JsonNode.Parse(json));
        foreach (var json in new[]
        {
            "true", "{}", "[]", "[null, 1, \"x\"]", $$"""[{"id":"{{id}}","allowed":true}]""", $$"""[{"id":"{{id}}","signer":"{{team}}","allowed":"true"}]""",
            $$"""[{"id":"{{id}}","signer":"SOMEONE","allowed":true}]""", $$"""[{"id":"{{id}}.dev","signer":"{{team}}","allowed":true}]""",
        })
        {
            Set(json);
            Assert.Equal(ApprovalState.Needed, rig.Apps.StateOf(ApiRig.Pmo));
        }
        Set($$"""[{"id":"{{id}}","signer":"{{team}}","allowed":true},{"id":"{{id}}","signer":"{{team}}","allowed":false}]""");
        Assert.Equal(ApprovalState.Denied, rig.Apps.StateOf(ApiRig.Pmo));

        Set("""[{"id":"future","shape":[1]}]""");
        rig.Apps.Answer(ApiRig.Pmo, true);
        rig.Apps.Answer(ApiRig.Pmo, false);
        rig.Apps.Forget(ApiRig.Pmo.Id, ApiRig.Pmo.Signer);
        Assert.Equal("""[{"id":"future","shape":[1]}]""", rig.Settings.GetNode(ApprovedApps.SettingsKey)!.ToJsonString());
    }
}
