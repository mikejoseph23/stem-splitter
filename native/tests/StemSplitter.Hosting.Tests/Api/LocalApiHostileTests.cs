#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text;
using System.Text.Json;
using StemSplitter.Core.LocalApi;
using StemSplitter.Core.Platform;
using StemSplitter.Hosting.Api;
using StemSplitter.Platform.Mac.Api;

namespace StemSplitter.Hosting.Tests.Api;

/// <summary>What the server does with callers and bytes that aren't Play Music Online's.</summary>
public class LocalApiHostileTests
{
    private const string Status = """{"jsonrpc":"2.0","id":3,"method":"status"}""";

    // What browsers send, taken from Chrome's and Safari's requests: the first line and typical headers.
    public static TheoryData<string> BrowserBytes => new()
    {
        "GET / HTTP/1.1\r\nHost: 127.0.0.1:51234\r\nConnection: keep-alive\r\nsec-ch-ua: \"Chromium\";v=\"148\"\r\nUser-Agent: Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/148.0.0.0 Safari/537.36\r\nAccept: */*\r\nOrigin: https://example.com\r\n\r\n",
        "GET /favicon.ico HTTP/1.1\r\nHost: 127.0.0.1:51234\r\nAccept: image/webp,image/avif,*/*;q=0.8\r\nUser-Agent: Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Safari/605.1.15\r\n\r\n",
        "POST / HTTP/1.1\r\nHost: 127.0.0.1:51234\r\nContent-Type: text/plain\r\nContent-Length: 122\r\nOrigin: https://example.com\r\n\r\nstem-splitter-api 1\n" + ApiClient.HelloLine + "\n",
        "POST / HTTP/1.1\r\nHost: 127.0.0.1:51234\r\nContent-Type: application/x-www-form-urlencoded\r\nContent-Length: 9\r\n\r\nsong=true",
        "OPTIONS / HTTP/1.1\r\nHost: 127.0.0.1:51234\r\nAccess-Control-Request-Method: POST\r\nAccess-Control-Request-Private-Network: true\r\nOrigin: https://example.com\r\n\r\n",
        "GET / HTTP/1.1\r\nHost: 127.0.0.1:51234\r\nConnection: Upgrade\r\nUpgrade: websocket\r\nOrigin: https://example.com\r\nSec-WebSocket-Version: 13\r\nSec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\n\r\n",
        "PRI * HTTP/2.0\r\n\r\nSM\r\n\r\n",
        "\u0016\u0003\u0001\u0002\u0000\u0001\u0000\u0001\u00fc\u0003\u0003", // the start of a TLS handshake
        "stem-splitter-api 2\n" + ApiClient.HelloLine + "\n",
        "stem-splitter-api 1\r\n" + ApiClient.HelloLine + "\n",
        "Stem-splitter-api 1\n" + ApiClient.HelloLine + "\n",
        "\n",
        ApiClient.HelloLine + "\n",
    };

    [Theory]
    [MemberData(nameof(BrowserBytes))]
    public async Task Anything_but_the_preface_closes_the_connection_without_a_byte(string bytes)
    {
        await using var rig = ApiRig.Started();
        var client = await rig.Connect();
        try { await client.SendBytes(Encoding.Latin1.GetBytes(bytes)); }
        catch (IOException) { } // closed while we were still sending
        Assert.Equal(0, await client.BytesUntilClosed());
        Assert.Empty(rig.Songs.Calls);
        Assert.Equal(0, rig.Prompt.Asked);
    }

    [Fact]
    public async Task The_first_wrong_byte_closes_it_without_waiting_for_the_rest()
    {
        await using var rig = ApiRig.Started();
        var client = await rig.Connect();
        await client.Send("stem-splitter-apX");
        Assert.Equal(0, await client.BytesUntilClosed());
    }

    [Fact]
    public async Task A_caller_that_fails_the_check_gets_nothing_and_asks_the_user_nothing()
    {
        await using var rig = ApiRig.Started(allowed: false);
        rig.Identify = () => CallerVerdict.Refuse("not signed");
        for (int i = 0; i < 20; i++)
        {
            var client = await rig.Connect();
            try { await client.Send(ApiClient.Preface + ApiClient.HelloLine + "\n" + """{"jsonrpc":"2.0","id":2,"method":"approve"}""" + "\n"); }
            catch (IOException) { }
            Assert.Equal(0, await client.BytesUntilClosed());
        }
        Assert.Equal(0, rig.Prompt.Asked);
        Assert.Empty(rig.Songs.Calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("stem-splitter-")]
    [InlineData("stem-splitter-api 1\n")]
    [InlineData("stem-splitter-api 1\n{\"jsonrpc\":\"2.0\",\"id\":1,")]
    [InlineData("stem-splitter-api 1\n{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"hello\",\"params\":{\"api\":0}}\n")] // hello was refused
    public async Task Hello_must_be_complete_within_five_seconds(string sent)
    {
        await using var rig = ApiRig.Started();
        var client = await rig.Connect();
        await client.Send(sent);
        await ApiRig.Until(() => rig.Server.ConnectionCount == 1, "the connection is taken");
        if (sent.EndsWith("}}\n", StringComparison.Ordinal))
            Assert.Equal("api_too_old", (await client.Json()).GetProperty("error").GetProperty("data").GetProperty("reason").GetString());
        rig.Time.Advance(TimeSpan.FromSeconds(4.9));
        await client.Nothing();
        rig.Time.Advance(TimeSpan.FromSeconds(0.2));
        Assert.Equal(0, await client.BytesUntilClosed());
    }

    [Fact]
    public async Task After_hello_a_connection_stays_open_as_long_as_the_client_likes()
    {
        await using var rig = ApiRig.Started();
        var client = await rig.Greeted();
        rig.Time.Advance(TimeSpan.FromHours(5));
        Assert.True((await client.Call(Status)).TryGetProperty("result", out _));
    }

    [Theory]
    [InlineData(Status)]
    [InlineData("""{"jsonrpc":"2.0","id":3,"method":"split","params":{"song":"9121de8acf83f7a9-htdemucs"}}""")]
    [InlineData("""{"jsonrpc":"2.0","id":3,"method":"approve"}""")]
    [InlineData("""{"jsonrpc":"2.0","method":"hello","params":{"api":1}}""")] // a notification
    [InlineData("""{"jsonrpc":"2.0","id":3,"method":"nonsense"}""")]
    public async Task Any_first_message_but_hello_closes_the_connection(string line)
    {
        await using var rig = ApiRig.Started();
        var client = await rig.Connect();
        await client.Send(ApiClient.Preface + line + "\n");
        Assert.Equal(0, await client.BytesUntilClosed());
        Assert.Empty(rig.Songs.Calls);
        Assert.Equal(0, rig.Prompt.Asked);
    }

    [Theory]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"hello"}""")]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"hello","params":{"api":"1"}}""")]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"hello","params":{"api":1.5}}""")]
    public async Task A_hello_without_a_whole_api_number_is_told_so_and_may_try_again(string line)
    {
        await using var rig = ApiRig.Started();
        var client = await rig.Connect();
        await client.Send(ApiClient.Preface);
        Assert.Equal(-32602, (await client.Call(line)).GetProperty("error").GetProperty("code").GetInt32());
        Assert.True((await client.Call(ApiClient.HelloLine)).TryGetProperty("result", out _));
    }

    [Theory]
    [InlineData("", -32700)]
    [InlineData("nonsense", -32700)]
    [InlineData("""{"jsonrpc":"2.0","id":3,"method":"status" """, -32700)]
    [InlineData("""{"jsonrpc":"2.0","id":3,"method":"status"} {}""", -32700)]
    [InlineData("""{"jsonrpc":"2.0","id":3,"method":"\ud800"}""", -32700)]
    [InlineData("\uFEFF" + Status, -32700)]                                    // a byte order mark
    [InlineData("7", -32600)]
    [InlineData("\"status\"", -32600)]
    [InlineData("null", -32600)]
    [InlineData("{}", -32600)]
    [InlineData("""{"id":3,"method":"status"}""", -32600)]
    [InlineData("""{"jsonrpc":"1.0","id":3,"method":"status"}""", -32600)]
    [InlineData("""{"jsonrpc":2.0,"id":3,"method":"status"}""", -32600)]
    [InlineData("""{"jsonrpc":"2.0","id":3,"method":7}""", -32600)]
    [InlineData("""{"jsonrpc":"2.0","id":3,"result":{}}""", -32600)]
    [InlineData("""{"jsonrpc":"2.0","id":3,"method":"status","params":[1]}""", -32600)]
    [InlineData("""{"jsonrpc":"2.0","id":3,"method":"status","params":"x"}""", -32600)]
    [InlineData("""{"jsonrpc":"2.0","id":null,"method":"status"}""", -32600)]
    [InlineData("""{"jsonrpc":"2.0","id":1.5,"method":"status"}""", -32600)]
    [InlineData("""{"jsonrpc":"2.0","id":{},"method":"status"}""", -32600)]
    [InlineData("""{"jsonrpc":"2.0","id":123456789012345678901234567890,"method":"status"}""", -32600)]
    public async Task A_broken_message_is_answered_without_an_id_and_closes_the_connection(string line, int code)
    {
        await using var rig = ApiRig.Started();
        var client = await rig.Greeted();
        await client.SendLine(line + "\n" + Status); // what follows is never looked at
        var answer = await client.Json();
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("id").ValueKind);
        Assert.Equal(code, answer.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal("invalid_request", answer.GetProperty("error").GetProperty("data").GetProperty("reason").GetString());
        Assert.False(answer.GetProperty("error").GetProperty("data").GetProperty("retry").GetBoolean());
        Assert.Equal(0, await client.BytesUntilClosed());
        Assert.Empty(rig.Songs.Calls);
    }

    [Fact]
    public async Task Broken_text_and_deep_nesting_are_not_valid_json()
    {
        await using var rig = ApiRig.Started();
        foreach (var bytes in new[] { [.. "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\""u8, 0xff, 0xfe, .. "\"}\n"u8], Encoding.UTF8.GetBytes("{\"x\":" + new string('[', 30000) + "\n") })
        {
            var client = await rig.Greeted();
            await client.SendBytes(bytes);
            Assert.Equal(-32700, (await client.Json()).GetProperty("error").GetProperty("code").GetInt32());
            Assert.Equal(0, await client.BytesUntilClosed());
        }
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[" + Status + "]")]
    public async Task A_batch_closes_the_connection(string line)
    {
        await using var rig = ApiRig.Started();
        var client = await rig.Greeted();
        await client.SendLine(line);
        Assert.Equal(0, await client.BytesUntilClosed());
        Assert.Empty(rig.Songs.Calls);
    }

    [Fact]
    public async Task A_message_may_be_65536_bytes_long_with_its_line_feed_and_not_one_more()
    {
        await using var rig = ApiRig.Started();
        string Padded(int bytes) => Status[..^1] + ",\"x\":\"" + new string('a', bytes - Status.Length - 8) + "\"}\n";
        Assert.Equal(65536, Padded(65536).Length);
        var client = await rig.Greeted();
        for (int i = 0; i < 3; i++)
        {
            await client.Send(Padded(65536));
            Assert.True((await client.Json()).TryGetProperty("result", out _));
        }
        try { await client.Send(Padded(65537)); }
        catch (IOException) { }
        Assert.Equal(0, await client.BytesUntilClosed());
    }

    [Fact]
    public async Task An_endless_line_closes_the_connection()
    {
        await using var rig = ApiRig.Started();
        var client = await rig.Greeted();
        var chunk = Encoding.UTF8.GetBytes(new string(' ', 8192));
        await Assert.ThrowsAnyAsync<IOException>(async () => { for (int i = 0; i < 100_000; i++) await client.SendBytes(chunk); });
    }

    [Fact]
    public async Task Lines_may_arrive_a_byte_at_a_time_or_many_at_once()
    {
        await using var rig = ApiRig.Started();
        var client = await rig.Connect();
        foreach (var b in Encoding.UTF8.GetBytes(ApiClient.Preface + ApiClient.HelloLine + "\r\n" + Status + "\n")) await client.SendBytes([b]);
        Assert.Equal(1, (await client.Json()).GetProperty("id").GetInt32());
        Assert.Equal(3, (await client.Json()).GetProperty("id").GetInt32());
        await client.Send(string.Concat(Enumerable.Range(100, 10).Select(i => Status.Replace("3", i.ToString(), StringComparison.Ordinal) + "\n")));
        var ids = new List<int>();
        for (int i = 0; i < 10; i++) ids.Add((await client.Json()).GetProperty("id").GetInt32());
        Assert.Equal(Enumerable.Range(100, 10), ids.Order());
    }

    [Fact]
    public async Task Sixteen_calls_may_wait_and_the_seventeenth_closes_the_connection()
    {
        await using var rig = ApiRig.Started();
        var wait = new TaskCompletionSource<SongProgress>();
        rig.Songs.OnRequest = (_, _, _) => wait.Task;
        const string split = """{"jsonrpc":"2.0","id":9,"method":"split","params":{"song":"9121de8acf83f7a9-htdemucs"}}""";
        var client = await rig.Greeted();
        for (int i = 0; i < 16; i++) await client.SendLine(split);
        await ApiRig.Until(() => rig.Songs.Calls.Count == 16, "all sixteen are asked");
        await client.Nothing();
        await client.SendLine(split);
        Assert.Equal(0, await client.BytesUntilClosed());
        Assert.Equal(16, rig.Songs.Calls.Count);
        wait.SetResult(new(ApiRig.Song, SongState.Done, 1, 1));
    }

    [Fact]
    public async Task A_client_that_never_reads_is_cut_off()
    {
        await using var rig = ApiRig.Started();
        var client = await rig.Greeted();
        for (int i = 0; i < 100_000 && rig.Server.ConnectionCount > 0; i++)
            rig.Songs.Raise(ApiRig.Pmo, new(ApiRig.Song, i % 2 == 0 ? SongState.Queued : SongState.Splitting, i, 100_000));
        await ApiRig.Until(() => rig.Server.ConnectionCount == 0, "the connection is closed");
    }

    [Fact]
    public async Task Four_connections_are_served_a_fifth_is_closed_and_a_place_becomes_free()
    {
        await using var rig = ApiRig.Started();
        var open = new List<ApiClient>();
        for (int i = 0; i < 4; i++) open.Add(await rig.Greeted());
        for (int i = 0; i < 30; i++) // a flood of them
        {
            var fifth = await rig.Connect();
            Assert.Equal(0, await fifth.BytesUntilClosed());
        }
        foreach (var client in open) Assert.True((await client.Call(Status)).TryGetProperty("result", out _));
        open[0].Dispose();
        await ApiRig.Until(() => rig.Server.ConnectionCount == 3, "a place is free");
        await rig.Greeted();
    }

    [Fact]
    public async Task Clients_that_come_and_go_leave_nothing_behind()
    {
        await using var rig = ApiRig.Started();
        for (int i = 0; i < 100; i++)
        {
            using var client = await rig.Connect();
            if (i % 3 == 0) try { await client.Send(ApiClient.Preface); } catch (IOException) { }
        }
        await ApiRig.Until(() => rig.Server.ConnectionCount == 0, "every connection is gone");
        await rig.Greeted();
    }

    // ------------------------------------------------------------------------------------------ starting and stopping

    [Fact]
    public async Task Stopping_closes_every_client_and_the_endpoint()
    {
        await using var rig = ApiRig.Started();
        var client = await rig.Greeted();
        var waiting = await rig.Greeted();
        await waiting.Send("{\"half\":");
        await rig.Server.DisposeAsync().AsTask().WaitAsync(ApiRig.Patience);
        Assert.Equal(0, await client.BytesUntilClosed());
        Assert.Equal(0, await waiting.BytesUntilClosed());
        Assert.False(rig.Server.Status.Supported);
        Assert.False(File.Exists(rig.EndpointFile));
        rig.Server.Start(); // a stopped server stays stopped
        Assert.False(rig.Server.Status.Supported);
    }

    private sealed class BrokenTransport : ILocalApiTransport
    {
        public Capability Availability => Capability.Yes;
        public ILocalApiListener Listen(string version) => throw new IOException("/a/path nobody should see");
    }

    [Fact]
    public async Task A_transport_that_cant_start_leaves_the_app_alone()
    {
        await using var rig = new ApiRig();
        await using var server = new LocalApiServer(new BrokenTransport(), rig.Songs, new ApprovalDesk(rig.Apps, rig.Prompt), "2.2.0");
        server.Start();
        Assert.False(server.Status.Supported);
        Assert.DoesNotContain("/a/path", server.Status.Reason);
        await using var off = new LocalApiServer(new NoLocalApiTransport("because"), rig.Songs, new ApprovalDesk(rig.Apps, rig.Prompt), "2.2.0");
        off.Start();
        Assert.Equal("because", off.Status.Reason);
    }

    [Fact]
    public async Task A_second_copy_stays_off_and_the_first_keeps_serving()
    {
        await using var rig = ApiRig.Started();
        if (!OperatingSystem.IsWindows()) // the Mac tells copies apart by process, so pretend the file is another's
        {
            var json = File.ReadAllText(rig.EndpointFile).Replace($"\"pid\":{Environment.ProcessId}", $"\"pid\":{ParentPid()}", StringComparison.Ordinal);
            File.WriteAllText(rig.EndpointFile, json);
        }
        await using var second = new LocalApiServer(rig.Transport, rig.Songs, new ApprovalDesk(rig.Apps, rig.Prompt), "2.2.0");
        second.Start();
        Assert.False(second.Status.Supported);
        await rig.Greeted();
    }

    private static int ParentPid()
    {
        using var ps = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/bin/ps", $"-o ppid= -p {Environment.ProcessId}") { RedirectStandardOutput = true })!;
        return int.Parse(ps.StandardOutput.ReadToEnd().Trim());
    }

    [Fact]
    public async Task The_endpoint_file_is_the_users_own_and_replaces_one_a_crash_left()
    {
        if (OperatingSystem.IsWindows()) return; // there the pipe's name is all there is
        await using var rig = new ApiRig();
        Directory.CreateDirectory(rig.EndpointFolder);
        File.WriteAllText(rig.EndpointFile, """{"transport":1,"port":1,"pid":999999,"version":"2.2.0","started":1}""");
        long before = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        rig.Server.Start();
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(rig.EndpointFile));
        var json = JsonDocument.Parse(File.ReadAllText(rig.EndpointFile)).RootElement;
        Assert.Equal(["transport", "port", "pid", "version", "started"], json.EnumerateObject().Select(p => p.Name));
        Assert.Equal(1, json.GetProperty("transport").GetInt32());
        Assert.Equal(Environment.ProcessId, json.GetProperty("pid").GetInt32());
        Assert.Equal("2.2.0", json.GetProperty("version").GetString());
        Assert.InRange(json.GetProperty("started").GetInt64(), before, before + 60);
        Assert.Equal([rig.EndpointFile], Directory.GetFiles(rig.EndpointFolder)); // no temporary file
        await rig.Greeted();
        var listening = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Where(e => e.Port == rig.Port).ToList();
        Assert.Equal(System.Net.IPAddress.Loopback, Assert.Single(listening).Address);
    }

    [Fact]
    public async Task A_file_that_is_no_longer_ours_is_left_alone()
    {
        if (OperatingSystem.IsWindows()) return;
        await using var rig = ApiRig.Started();
        const string others = """{"transport":1,"port":1,"pid":1,"version":"9.9.9","started":1}""";
        File.WriteAllText(rig.EndpointFile, others);
        await rig.Server.DisposeAsync();
        Assert.Equal(others, File.ReadAllText(rig.EndpointFile));
    }
}
