#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Player;
using StemSplitter.Hosting.Control;

namespace StemSplitter.Hosting.Tests;

/// <summary>Tests that open a socket share one collection, so two of them never fight over a path.</summary>
[Collection("control-socket")]
public class ControlServerTests : IAsyncLifetime
{
    private readonly string _temp = Directory.CreateTempSubdirectory("ssk").FullName; // short: a socket path is limited to about 100 bytes
    private readonly List<IAsyncDisposable> _cleanup = new();

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var item in _cleanup.AsEnumerable().Reverse()) await item.DisposeAsync();
        try { Directory.Delete(_temp, recursive: true); } catch (IOException) { }
    }

    private string Endpoint => Path.Combine(_temp, "c.sock");

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private ControlServer Serve(params ICommandHandler[] handlers)
    {
        var server = new ControlServer(new LocalCommandBus(handlers), new Lazy<IPlayer>(() => throw new InvalidOperationException("no player")), Endpoint);
        _cleanup.Add(server);
        return server;
    }

    private async Task<RemoteCommandBus> Connect()
    {
        var client = await RemoteCommandBus.TryConnectAsync(Endpoint);
        Assert.NotNull(client);
        _cleanup.Add(client!);
        return client!;
    }

    private static ScriptedHandler Echo(string name = CommandNames.Play) =>
        new(name, (_, _) => Task.FromResult<object>(new TransportResult(PlayerStatus.Playing, 1)));

    [Fact]
    public async Task A_client_that_connects_as_the_listener_is_disposed_leaves_no_pipe_nobody_serves()
    {
        if (!OperatingSystem.IsWindows()) return; // a Unix socket's file goes away with its listener
        // The pending accept can complete with the client that arrived a moment before the dispose. The listener used to
        // make its next pipe instance anyway, and every later client connected to it and waited for good (the command
        // line hung after its host had stopped).
        for (int i = 0; i < 40; i++)
        {
            string endpoint = Path.Combine(_temp, $"race{i}.pipe");
            string name = ControlTransport.PipeName(endpoint);
            var listener = await ControlTransport.ListenAsync(endpoint, CancellationToken.None);
            var accept = listener.AcceptAsync(CancellationToken.None);
            await using (var client = new System.IO.Pipes.NamedPipeClientStream(".", name, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous))
            {
                await client.ConnectAsync(5000);
                listener.Dispose();
                try { await using var served = await accept; }
                catch (Exception ex) when (ex is ObjectDisposedException or IOException or OperationCanceledException) { } // refused: fine
            }
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (ControlTransport.PipeExists(name) && DateTime.UtcNow < deadline) await Task.Delay(5);
            Assert.False(ControlTransport.PipeExists(name), $"round {i}: the pipe is still there after the listener and both ends are gone");
        }
    }

    [Fact]
    public async Task The_socket_is_readable_and_writable_by_its_owner_only_and_goes_away_with_the_server()
    {
        if (OperatingSystem.IsWindows()) return;
        var server = Serve(Echo());
        await server.StartAsync();
        Assert.True(server.Listening);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Endpoint));

        await server.DisposeAsync();
        Assert.False(server.Listening);
        Assert.False(File.Exists(Endpoint));
    }

    [Fact]
    public async Task A_socket_file_nobody_serves_is_removed_and_replaced()
    {
        if (OperatingSystem.IsWindows()) return;
        File.WriteAllBytes(Endpoint, Array.Empty<byte>()); // a file where the socket was, left by a host that died
        Assert.True(File.Exists(Endpoint));
        Assert.Null(await RemoteCommandBus.TryConnectAsync(Endpoint)); // nothing answers there

        var server = Serve(Echo());
        await server.StartAsync();
        var client = await Connect();
        Assert.Null(CommandJson.ErrorOf(await client.ExecuteAsync("play", Json("{}"), null, CancellationToken.None)));
    }

    [Fact]
    public async Task A_second_host_finds_the_live_socket_and_refuses_while_the_first_keeps_serving()
    {
        var first = Serve(Echo());
        await first.StartAsync();
        var second = Serve(Echo());

        var ex = await Assert.ThrowsAsync<ControlEndpointException>(() => second.StartAsync());
        Assert.Contains("already running", ex.Message);
        Assert.Contains(Endpoint, ex.Message);
        await Assert.ThrowsAsync<ControlEndpointException>(() => second.EnsureFreeAsync());
        Assert.False(second.Listening);

        var client = await Connect();
        Assert.Null(CommandJson.ErrorOf(await client.ExecuteAsync("play", Json("{}"), null, CancellationToken.None)));
    }

    [Fact]
    public async Task A_path_over_the_limit_is_refused_with_a_sentence()
    {
        if (OperatingSystem.IsWindows()) return;
        var server = new ControlServer(new LocalCommandBus(Array.Empty<ICommandHandler>()), new Lazy<IPlayer>(() => throw new InvalidOperationException()),
            Path.Combine(_temp, new string('x', 120) + ".sock"));
        var ex = await Assert.ThrowsAsync<ControlEndpointException>(() => server.StartAsync());
        Assert.Contains("too long", ex.Message);
        await server.DisposeAsync();
    }

    [Fact]
    public async Task Nothing_listening_means_no_connection_not_an_exception()
    {
        Assert.Null(await RemoteCommandBus.TryConnectAsync(Endpoint));
    }

    [Fact]
    public async Task Results_errors_unknown_commands_and_progress_cross_the_socket()
    {
        var progressHandler = new ScriptedHandler(CommandNames.Split, (_, ctx) =>
        {
            ctx.Report("halfway", 0.5);
            return Task.FromResult<object>(new SplitResult("id", "title", "out", new[] { "a.wav" }));
        });
        var failing = new ScriptedHandler(CommandNames.Pause, (_, _) => throw new PlayerRefusedException("Nothing is playing."));
        await Serve(Echo(), progressHandler, failing).StartAsync();
        var client = await Connect();

        var ok = await client.ExecuteAsync("play", Json("{}"), null, CancellationToken.None);
        Assert.Equal("playing", ok.GetProperty("status").GetString());

        var seen = new List<CommandProgress>();
        var split = await client.ExecuteAsync("split", Json("""{"input":"x"}"""), new Inline(seen.Add), CancellationToken.None);
        Assert.Equal("title", split.GetProperty("title").GetString());
        Assert.True(await Eventually(() => { lock (seen) return seen.Count > 0; }), "progress never arrived");
        lock (seen) Assert.Equal(new CommandProgress("halfway", 0.5), seen[0]);

        Assert.Equal("Nothing is playing.", CommandJson.ErrorOf(await client.ExecuteAsync("pause", Json("{}"), null, CancellationToken.None)));
        Assert.Contains("frobnicate", CommandJson.ErrorOf(await client.ExecuteAsync("frobnicate", Json("{}"), null, CancellationToken.None)));
    }

    [Fact]
    public async Task Two_clients_are_served_at_the_same_time()
    {
        var release = new TaskCompletionSource();
        var entered = new TaskCompletionSource();
        var slow = new ScriptedHandler(CommandNames.Seek, async (_, _) =>
        {
            entered.SetResult();
            await release.Task;
            return new TransportResult(PlayerStatus.Paused, 9);
        });
        var server = Serve(Echo(), slow);
        await server.StartAsync();
        var a = await Connect();
        var b = await Connect();

        var blocked = a.ExecuteAsync("seek", Json("""{"seconds":9}"""), null, CancellationToken.None);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        // While A waits inside the host, B is answered.
        var other = await b.ExecuteAsync("play", Json("{}"), null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("playing", other.GetProperty("status").GetString());
        Assert.False(blocked.IsCompleted);
        Assert.Equal(2, server.ClientCount);

        release.SetResult();
        var finished = await blocked.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(9, finished.GetProperty("position").GetDouble());
    }

    [Fact]
    public async Task A_client_that_disconnects_in_the_middle_of_a_command_cancels_it_and_the_host_carries_on()
    {
        var entered = new TaskCompletionSource();
        var cancelled = new TaskCompletionSource();
        var slow = new ScriptedHandler(CommandNames.Seek, async (_, ctx) =>
        {
            entered.SetResult();
            try { await Task.Delay(Timeout.Infinite, ctx.Ct); }
            catch (OperationCanceledException) { cancelled.SetResult(); throw; }
            return new TransportResult(PlayerStatus.Paused, 0);
        });
        var server = Serve(Echo(), slow);
        await server.StartAsync();

        var doomed = await Connect();
        var running = doomed.ExecuteAsync("seek", Json("""{"seconds":1}"""), null, CancellationToken.None);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await doomed.DisposeAsync(); // the client goes away

        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var result = await running.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(RemoteCommandBus.ConnectionLostSentence, CommandJson.ErrorOf(result));
        Assert.True(await Eventually(() => server.ClientCount == 0));

        var next = await Connect();
        Assert.Null(CommandJson.ErrorOf(await next.ExecuteAsync("play", Json("{}"), null, CancellationToken.None)));
    }

    [Fact]
    public async Task A_host_that_goes_away_under_a_waiting_command_gives_a_sentence_not_an_exception()
    {
        var entered = new TaskCompletionSource();
        var slow = new ScriptedHandler(CommandNames.Seek, async (_, ctx) =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.Infinite, ctx.Ct);
            return new TransportResult(PlayerStatus.Paused, 0);
        });
        var server = Serve(slow);
        await server.StartAsync();
        var client = await Connect();
        var running = client.ExecuteAsync("seek", Json("""{"seconds":1}"""), null, CancellationToken.None);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await server.DisposeAsync();

        var result = await running.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(RemoteCommandBus.ConnectionLostSentence, CommandJson.ErrorOf(result));
        Assert.True(await Eventually(() => !client.Connected));
    }

    [Fact]
    public async Task Cancelling_a_call_cancels_the_command_on_the_host()
    {
        var entered = new TaskCompletionSource();
        var cancelled = new TaskCompletionSource();
        var slow = new ScriptedHandler(CommandNames.Seek, async (_, ctx) =>
        {
            entered.SetResult();
            try { await Task.Delay(Timeout.Infinite, ctx.Ct); }
            catch (OperationCanceledException) { cancelled.SetResult(); throw; }
            return new TransportResult(PlayerStatus.Paused, 0);
        });
        await Serve(slow).StartAsync();
        var client = await Connect();
        using var cts = new CancellationTokenSource();
        var running = client.ExecuteAsync("seek", Json("""{"seconds":1}"""), null, cts.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        cts.Cancel();
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
    }

    [Fact]
    public async Task The_wire_is_newline_delimited_JSON_RPC_that_any_client_can_speak()
    {
        if (OperatingSystem.IsWindows()) return;
        await Serve(Echo()).StartAsync();
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(Endpoint));
        using var stream = new NetworkStream(socket);
        await stream.WriteAsync(Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":7,"method":"execute","params":{"name":"play","args":{}}}""" + "\n"));

        using var reader = new StreamReader(stream, Encoding.UTF8);
        string line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)) ?? "";
        using var reply = JsonDocument.Parse(line);
        Assert.True(reply.RootElement.TryGetProperty("result", out _), line);
        Assert.Equal("2.0", reply.RootElement.GetProperty("jsonrpc").GetString());
        Assert.Equal(7, reply.RootElement.GetProperty("id").GetInt32());
        Assert.Equal("playing", reply.RootElement.GetProperty("result").GetProperty("status").GetString());
    }

    private static async Task<bool> Eventually(Func<bool> condition)
    {
        for (int i = 0; i < 200; i++)
        {
            if (condition()) return true;
            await Task.Delay(25);
        }
        return false;
    }

    private sealed class Inline : IProgress<CommandProgress>
    {
        private readonly Action<CommandProgress> _handler;

        public Inline(Action<CommandProgress> handler) => _handler = handler;

        public void Report(CommandProgress value) => _handler(value);
    }
}
