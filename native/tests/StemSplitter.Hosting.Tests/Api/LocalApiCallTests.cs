#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text.Json;
using System.Text.RegularExpressions;
using StemSplitter.Core.LocalApi;

namespace StemSplitter.Hosting.Tests.Api;

/// <summary>Every call, answer and state of docs/local-api.md, over the real transport.</summary>
public class LocalApiCallTests
{
    private const string Song = ApiRig.Song;

    private static string Request(string method, string? song = Song, int id = 5) =>
        song is null ? $$"""{"jsonrpc":"2.0","id":{{id}},"method":"{{method}}"}""" : $$$"""{"jsonrpc":"2.0","id":{{{id}}},"method":"{{{method}}}","params":{"song":"{{{song}}}"}}""";

    private static string? Reason(JsonElement answer) => answer.GetProperty("error").GetProperty("data").GetProperty("reason").GetString();

    [Fact]
    public async Task Hello_answers_as_the_contract_shows_it()
    {
        await using var rig = ApiRig.Started(allowed: false);
        var client = await rig.Connect();
        await client.Send(ApiClient.Preface + ApiClient.HelloLine + "\n"); // together, as allowed
        Assert.Equal("""{"jsonrpc":"2.0","id":1,"result":{"api":1,"min_api":1,"version":"2.2.0","library_format":3,"approval":"needed"}}""", await client.Line());
    }

    [Fact]
    public async Task Status_says_ready_and_lists_this_clients_queue()
    {
        await using var rig = ApiRig.Started();
        rig.Songs.Queue.Add(new(Song, SongState.Splitting, 7, 24));
        rig.Songs.Queue.Add(new("5be0c1d2a3f49687-htdemucs", SongState.Queued, 0, 0, Position: 2));
        var client = await rig.Greeted();
        await client.SendLine(Request("status", null, 4));
        Assert.Equal("""{"jsonrpc":"2.0","id":4,"result":{"ready":true,"queue":[{"song":"9121de8acf83f7a9-htdemucs","state":"splitting","ready":7,"total":24},{"song":"5be0c1d2a3f49687-htdemucs","state":"queued","position":2,"ready":0,"total":0}]}}""", await client.Line());
        Assert.Equal("queue com.playmusiconline.PlayMusicOnline", Assert.Single(rig.Songs.Calls));
    }

    [Theory]
    [InlineData(ApiReason.Starting, "starting")]
    [InlineData(ApiReason.ModelMissing, "model_missing")]
    [InlineData(ApiReason.LiveBusy, "live_busy")]
    [InlineData(ApiReason.LibraryUnavailable, "library_unavailable")]
    [InlineData(ApiReason.LibraryTooNew, "library_too_new")]
    public async Task Status_says_why_it_is_not_ready(ApiReason reason, string word)
    {
        await using var rig = ApiRig.Started();
        rig.Songs.NotReady = reason;
        var result = (await (await rig.Greeted()).Call(Request("status", null))).GetProperty("result");
        Assert.False(result.GetProperty("ready").GetBoolean());
        Assert.Equal(word, result.GetProperty("reason").GetString());
        Assert.NotEmpty(result.GetProperty("message").GetString()!);
        Assert.Equal(0, result.GetProperty("queue").GetArrayLength());
    }

    [Fact]
    public async Task A_queue_of_any_length_still_fits_in_one_message()
    {
        await using var rig = ApiRig.Started();
        for (int i = 0; i < 5000; i++) rig.Songs.Queue.Add(new($"live{i:x12}-" + new string('m', 64), SongState.Queued, int.MaxValue, int.MaxValue, int.MaxValue));
        var client = await rig.Greeted();
        await client.SendLine(Request("status", null));
        var line = await client.Line();
        Assert.True(line!.Length + 1 <= 65536, $"{line.Length} bytes");
    }

    [Fact]
    public async Task Split_and_cancel_answer_with_the_songs_state()
    {
        await using var rig = ApiRig.Started();
        var client = await rig.Greeted();
        await client.SendLine(Request("split"));
        Assert.Equal("""{"jsonrpc":"2.0","id":5,"result":{"song":"9121de8acf83f7a9-htdemucs","state":"queued","position":1,"ready":0,"total":0}}""", await client.Line());
        await client.SendLine(Request("cancel", id: 6));
        Assert.Equal("""{"jsonrpc":"2.0","id":6,"result":{"song":"9121de8acf83f7a9-htdemucs","state":"stopped","ready":9,"total":24}}""", await client.Line());
        Assert.Equal(["split " + Song, "cancel " + Song], rig.Songs.Calls);
    }

    [Theory]
    [InlineData(SongState.Splitting, "splitting")]
    [InlineData(SongState.Done, "done")]
    [InlineData(SongState.Stopped, "stopped")]
    [InlineData(SongState.Failed, "failed")]
    public async Task Every_state_has_its_word_and_only_a_queued_song_a_position(SongState state, string word)
    {
        await using var rig = ApiRig.Started();
        rig.Songs.OnRequest = (_, song, _) => Task.FromResult(new SongProgress(song, state, 3, 4, Position: 9));
        var result = (await (await rig.Greeted()).Call(Request("split"))).GetProperty("result");
        Assert.Equal(word, result.GetProperty("state").GetString());
        Assert.False(result.TryGetProperty("position", out _));
        Assert.Equal(3, result.GetProperty("ready").GetInt32());
    }

    [Theory]
    [InlineData(ApiReason.LiveBusy, -32010, "live_busy", true)]
    [InlineData(ApiReason.NotApproved, -32011, "not_approved", false)]
    [InlineData(ApiReason.Starting, -32012, "starting", true)]
    [InlineData(ApiReason.ModelMissing, -32013, "model_missing", true)]
    [InlineData(ApiReason.SongNotFound, -32014, "song_not_found", false)]
    [InlineData(ApiReason.NoSource, -32015, "no_source", false)]
    [InlineData(ApiReason.CannotReadAudio, -32016, "cannot_read_audio", false)]
    [InlineData(ApiReason.DiskFull, -32017, "disk_full", true)]
    [InlineData(ApiReason.LibraryUnavailable, -32018, "library_unavailable", true)]
    [InlineData(ApiReason.LibraryTooNew, -32019, "library_too_new", false)]
    [InlineData(ApiReason.ApiTooOld, -32020, "api_too_old", false)]
    [InlineData(ApiReason.Internal, -32021, "internal", true)]
    public async Task Every_refusal_has_its_code_reason_and_retry_in_answers_and_in_progress(ApiReason reason, int code, string word, bool retry)
    {
        await using var rig = ApiRig.Started();
        rig.Songs.OnRequest = (_, _, _) => throw new ApiRefusedException(reason);
        var client = await rig.Greeted();
        var error = (await client.Call(Request("split"))).GetProperty("error");
        void Check(JsonElement e)
        {
            Assert.Equal(code, e.GetProperty("code").GetInt32());
            Assert.Equal(word, e.GetProperty("data").GetProperty("reason").GetString());
            Assert.Equal(retry, e.GetProperty("data").GetProperty("retry").GetBoolean());
            Assert.NotEmpty(e.GetProperty("message").GetString()!);
        }
        Check(error);
        rig.Songs.Raise(ApiRig.Pmo, new(Song, SongState.Failed, 0, 0, Problem: reason));
        Check((await client.Json()).GetProperty("params").GetProperty("error"));
    }

    [Fact]
    public void The_error_table_is_the_documents()
    {
        string? doc = null;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null && doc is null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "docs", "local-api.md"))) doc = Path.Combine(dir.FullName, "docs", "local-api.md");
        if (doc is null) return; // the Windows lane sends no documents
        var rows = Regex.Matches(File.ReadAllText(doc), @"^\| `(\w+)` \| (-\d+) \| (true|false) \|", RegexOptions.Multiline)
            .Select(m => (m.Groups[1].Value, int.Parse(m.Groups[2].Value), m.Groups[3].Value == "true")).Order().ToList();
        Assert.Equal(rows, Enum.GetValues<ApiReason>().Select(r => ApiError.Of(r)).Select(e => (e.Reason, e.Code, e.Retry)).Order());
    }

    [Fact]
    public async Task What_went_wrong_inside_never_reaches_the_client()
    {
        await using var rig = ApiRig.Started();
        rig.Songs.OnRequest = (_, _, _) => throw new IOException("/Users/someone/Music/secret title.mp3 is locked");
        var client = await rig.Greeted();
        await client.SendLine(Request("split"));
        var line = (await client.Line())!;
        Assert.Contains("\"internal\"", line);
        Assert.DoesNotContain("secret", line);
        Assert.DoesNotContain("/", line);
    }

    [Theory]
    [InlineData("split", null)]                                        // no params at all
    [InlineData("split", "{}")]
    [InlineData("split", """{"song":17}""")]
    [InlineData("split", """{"song":null}""")]
    [InlineData("split", """{"song":["9121de8acf83f7a9-htdemucs"]}""")]
    [InlineData("split", """{"song":""}""")]
    [InlineData("split", """{"song":"/etc/passwd"}""")]
    [InlineData("split", """{"song":"..\\..\\settings.json"}""")]
    [InlineData("split", """{"song":"9121de8acf83f7a9-../../x"}""")]
    [InlineData("split", """{"song":"9121de8acf83f7a9-htdemucs/../x"}""")]
    [InlineData("split", """{"song":"9121de8acf83f7a9-htdemucs\n"}""")]
    [InlineData("split", """{"song":"9121de8acf83f7a9-htdemucs\u0000"}""")]
    [InlineData("split", """{"song":"9121de8acf83f7a9-\ud800"}""")]
    [InlineData("split", """{"song":"9121DE8ACF83F7A9-htdemucs"}""")]
    [InlineData("split", """{"song":"9121de8acf83f7a9-.htdemucs"}""")]
    [InlineData("split", """{"song":"parts7f3a9c1e5b20-htdemucs"}""")]
    [InlineData("split", """{"song":"https://example.com/a.mp3"}""")]
    [InlineData("cancel", """{"song":"../9121de8acf83f7a9-htdemucs"}""")]
    [InlineData("cancel", "{}")]
    public async Task Anything_but_a_song_id_is_refused_before_the_library_hears_of_it(string method, string? parameters)
    {
        await using var rig = ApiRig.Started();
        var client = await rig.Greeted();
        var answer = await client.Call($$"""{"jsonrpc":"2.0","id":7,"method":"{{method}}"{{(parameters is null ? "" : ",\"params\":" + parameters)}}}""");
        Assert.Equal(-32602, answer.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal("invalid_request", Reason(answer));
        Assert.Empty(rig.Songs.Calls);
        Assert.True((await client.Call(Request("status", null))).TryGetProperty("result", out _)); // and the connection stays open
    }

    [Theory]
    [InlineData("9121de8acf83f7a9-htdemucs")]
    [InlineData("live7f3a9c1e5b20-htdemucs")]
    [InlineData("parts7f3a9c1e5b20-none")]
    [InlineData("9121de8acf83f7a9-A.b_c-d")]
    public void The_documents_ids_are_ids(string id) => Assert.True(Core.Library.SongIds.IsSong(id));

    [Theory]
    [InlineData("library.delete")]
    [InlineData("settings.set")]
    [InlineData("execute")]
    [InlineData("subscribe")]
    [InlineData("play")]
    [InlineData("Hello")]
    [InlineData("")]
    public async Task Stem_Splitters_own_commands_are_unknown_here(string method)
    {
        await using var rig = ApiRig.Started();
        var client = await rig.Greeted();
        var answer = await client.Call(Request(method));
        Assert.Equal(-32601, answer.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal("invalid_request", Reason(answer));
        Assert.True((await client.Call(Request("status", null))).TryGetProperty("result", out _));
    }

    [Fact]
    public async Task Without_approval_only_hello_and_approve_work_and_taking_it_away_works_at_once()
    {
        await using var rig = ApiRig.Started();
        var client = await rig.Greeted();
        Assert.True((await client.Call(Request("split"))).TryGetProperty("result", out _));
        rig.Apps.Forget(ApiRig.Pmo.Id, ApiRig.Pmo.Signer);
        rig.Songs.Calls.Clear();
        foreach (var call in new[] { Request("status", null), Request("split"), Request("cancel"), Request("split", "not an id") })
            Assert.Equal("not_approved", Reason(await client.Call(call)));
        Assert.Empty(rig.Songs.Calls);
        rig.Songs.Raise(ApiRig.Pmo, new(Song, SongState.Splitting, 1, 2));
        Assert.Equal("needed", (await client.Call(ApiClient.HelloLine)).GetProperty("result").GetProperty("approval").GetString()); // no progress came first
    }

    [Fact]
    public async Task Unknown_keys_are_ignored_and_ids_come_back_as_they_were()
    {
        await using var rig = ApiRig.Started();
        var client = await rig.Greeted();
        var answer = await client.Call("""{"jsonrpc":"2.0","id":"a-\"7\"","method":"split","future":{"x":[1]},"params":{"song":"9121de8acf83f7a9-htdemucs","path":"/etc/passwd","priority":9}}""");
        Assert.Equal("a-\"7\"", answer.GetProperty("id").GetString());
        Assert.Equal("queued", answer.GetProperty("result").GetProperty("state").GetString());
        Assert.Equal(-9007199254740993, (await client.Call("""{"jsonrpc":"2.0","id":-9007199254740993,"method":"status"}""")).GetProperty("id").GetInt64());
    }

    [Fact]
    public async Task Answers_come_in_any_order_and_a_notification_gets_none()
    {
        await using var rig = ApiRig.Started();
        var slow = new TaskCompletionSource<SongProgress>();
        rig.Songs.OnRequest = (_, _, _) => slow.Task;
        var client = await rig.Greeted();
        await client.SendLine(Request("split", id: 10) + "\n" + """{"jsonrpc":"2.0","method":"cancel","params":{"song":"9121de8acf83f7a9-htdemucs"}}""" + "\n" + Request("status", null, 11));
        Assert.Equal(11, (await client.Json()).GetProperty("id").GetInt32());
        slow.SetResult(new(Song, SongState.Done, 2, 2));
        Assert.Equal(10, (await client.Json()).GetProperty("id").GetInt32());
        Assert.DoesNotContain(rig.Songs.Calls, c => c.StartsWith("cancel", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_library_that_takes_too_long_is_answered_for_after_five_seconds()
    {
        await using var rig = ApiRig.Started();
        var token = CancellationToken.None;
        rig.Songs.OnRequest = (_, _, ct) => { token = ct; return new TaskCompletionSource<SongProgress>().Task; };
        var client = await rig.Greeted();
        await client.SendLine(Request("split"));
        await ApiRig.Until(() => token.CanBeCanceled, "the library is asked");
        rig.Time.Advance(TimeSpan.FromSeconds(4.9));
        await client.Nothing();
        rig.Time.Advance(TimeSpan.FromSeconds(0.2));
        Assert.Equal("internal", Reason(await client.Json()));
        Assert.True(token.IsCancellationRequested);
    }

    [Fact]
    public async Task A_client_that_leaves_right_after_split_has_still_asked()
    {
        await using var rig = ApiRig.Started();
        var asked = new TaskCompletionSource<CancellationToken>();
        rig.Songs.OnRequest = (_, song, ct) => { asked.TrySetResult(ct); return new TaskCompletionSource<SongProgress>().Task; };
        var client = await rig.Greeted();
        await client.SendLine(Request("split"));
        var token = await asked.Task.WaitAsync(ApiRig.Patience);
        client.Dispose();
        await ApiRig.Until(() => rig.Server.ConnectionCount == 0, "the connection is gone");
        Assert.False(token.IsCancellationRequested);
        Assert.Equal(["split " + Song], rig.Songs.Calls); // and nothing was cancelled for it
    }

    // ------------------------------------------------------------------------------------------ progress

    [Fact]
    public async Task Progress_reads_as_the_contract_shows_it()
    {
        await using var rig = ApiRig.Started();
        var client = await rig.Greeted();
        rig.Songs.Raise(ApiRig.Pmo, new(Song, SongState.Splitting, 7, 24));
        Assert.Equal("""{"jsonrpc":"2.0","method":"progress","params":{"song":"9121de8acf83f7a9-htdemucs","state":"splitting","ready":7,"total":24}}""", await client.Line());
        rig.Songs.Raise(ApiRig.Pmo, new(Song, SongState.Failed, 0, 0, Problem: ApiReason.CannotReadAudio));
        var failed = await client.Json();
        Assert.Equal("""{"code":-32016,"message":"Stem Splitter can\u0027t read this audio file.","data":{"reason":"cannot_read_audio","retry":false}}""",
            failed.GetProperty("params").GetProperty("error").GetRawText());
    }

    [Fact]
    public async Task Counts_come_at_most_twice_a_second_and_a_change_of_state_at_once()
    {
        await using var rig = ApiRig.Started();
        var client = await rig.Greeted();
        async Task<(string, int)> Next() { var p = (await client.Json()).GetProperty("params"); return (p.GetProperty("state").GetString()!, p.GetProperty("ready").GetInt32()); }
        void Raise(SongState state, int ready) => rig.Songs.Raise(ApiRig.Pmo, new(Song, state, ready, 24));

        Raise(SongState.Queued, 0);
        Raise(SongState.Splitting, 0);
        Assert.Equal(("queued", 0), await Next());
        Assert.Equal(("splitting", 0), await Next());
        for (int i = 1; i <= 5; i++) Raise(SongState.Splitting, i);
        await client.Nothing();
        rig.Time.Advance(TimeSpan.FromSeconds(0.5));
        Assert.Equal(("splitting", 5), await Next()); // the newest, once
        Raise(SongState.Splitting, 6);
        await client.Nothing();
        Raise(SongState.Done, 24); // overtakes the count that was waiting
        Assert.Equal(("done", 24), await Next());
        rig.Time.Advance(TimeSpan.FromSeconds(5));
        await client.Nothing();
    }

    [Fact]
    public async Task Progress_goes_to_every_connection_of_the_app_that_asked_and_to_no_other_app()
    {
        await using var rig = ApiRig.Started();
        rig.Apps.Answer(ApiRig.PmoDev, true);
        var first = await rig.Greeted();
        var second = await rig.Greeted();
        rig.Identify = () => new CallerVerdict(ApiRig.PmoDev);
        var other = await rig.Greeted();
        rig.Songs.Raise(ApiRig.Pmo, new(Song, SongState.Splitting, 1, 24));
        Assert.Equal("progress", (await first.Json()).GetProperty("method").GetString());
        Assert.Equal("progress", (await second.Json()).GetProperty("method").GetString());
        await other.Nothing();
    }

    [Fact]
    public async Task The_answer_to_split_comes_before_its_progress()
    {
        await using var rig = ApiRig.Started();
        rig.Songs.OnRequest = async (_, song, _) =>
        {
            rig.Songs.Raise(ApiRig.Pmo, new(song, SongState.Splitting, 0, 2));
            rig.Songs.Raise(ApiRig.Pmo, new(song, SongState.Splitting, 1, 2));
            rig.Songs.Raise(ApiRig.Pmo, new(song, SongState.Done, 2, 2));
            await Task.Delay(50);
            return new(song, SongState.Queued, 0, 0, Position: 1);
        };
        var client = await rig.Greeted();
        Assert.Equal("queued", (await client.Call(Request("split"))).GetProperty("result").GetProperty("state").GetString());
        Assert.Equal("splitting", (await client.Json()).GetProperty("params").GetProperty("state").GetString());
        Assert.Equal("done", (await client.Json()).GetProperty("params").GetProperty("state").GetString());
    }
}
