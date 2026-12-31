#pragma warning disable xUnit1051 // every wait here has its own limit
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text.Json;
using StemSplitter.Core.Diagnostics;
using StemSplitter.Core.Library;
using StemSplitter.Core.LocalApi;
using StemSplitter.Core.Platform;
using StemSplitter.Platform.Mac.Api;
using StemSplitter.Platform.Windows.Api;

namespace StemSplitter.Hosting.Tests.Api;

/// <summary>A split another app asked for can be followed in the log from start to end, and the log says nothing about the person's songs.</summary>
public sealed class AppLogTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("stem-applog").FullName;
    private readonly string _pipe = "stem-splitter-log-test-" + Guid.NewGuid().ToString("N")[..12];

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    private string Library => Path.Combine(_temp, "Secret Folder");
    private string LogPath => Path.Combine(_temp, "data", "logs", LogFile.FileName);

    private async Task<ApiClient> Connect()
    {
        if (OperatingSystem.IsWindows())
        {
            var pipe = new NamedPipeClientStream(".", _pipe, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            await pipe.ConnectAsync((int)ApiRig.Patience.TotalMilliseconds);
            return new ApiClient(pipe);
        }
        int port = JsonDocument.Parse(File.ReadAllText(Path.Combine(Library, ".api", "endpoint.json"))).RootElement.GetProperty("port").GetInt32();
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        await socket.ConnectAsync(IPAddress.Loopback, port);
        return new ApiClient(new NetworkStream(socket, ownsSocket: true));
    }

    [Fact]
    public async Task A_split_from_another_app_is_in_the_log_and_the_song_is_not()
    {
        var verdict = CallerVerdict.Refuse("not signed as an app that may call");
        ILocalApiTransport transport = OperatingSystem.IsWindows()
            ? new WindowsPipeTransport(_pipe, _ => verdict)
            : new LoopbackTransport(Path.Combine(Library, ".api"), (_, _) => verdict, Capability.Yes);
        string id;
        await using (var app = AppHost.Create(HostOptions.ForTests(_temp) with
        {
            LibraryRoot = null, SharedLibraryRoot = Library, KeepsLog = true, LocalApiTransport = transport,
        }))
        {
            app.StartWithUi();
            await app.StartWithControlAsync();
            app.Host.Get<ApprovedApps>().Answer(ApiRig.Pmo, true);
            string source = Path.Combine(_temp, "Secret File.wav");
            File.WriteAllText(source, "no audio in here");
            id = StemLibrary.TrackIdForFile(source, "htdemucs");
            app.Library.AddSong(new NewSong(id, source, "Secret Title"));

            using (var stranger = await Connect()) Assert.Equal(0, await stranger.BytesUntilClosed());
            verdict = new CallerVerdict(ApiRig.Pmo);
            using var client = await Connect();
            await client.Send(ApiClient.Preface);
            await client.Call(ApiClient.HelloLine);
            Assert.True((await client.Call("""{"jsonrpc":"2.0","id":2,"method":"status"}""")).TryGetProperty("result", out _));
            await client.SendLine($$$"""{"jsonrpc":"2.0","id":3,"method":"split","params":{"song":"{{{id}}}"}}""");
            string? line;
            do line = await client.Line(); while (line is not null && !line.Contains("\"failed\""));
            Assert.NotNull(line);
        }

        string log = File.ReadAllText(LogPath);
        int at = 0;
        foreach (string step in new[]
        {
            "Stem Splitter ", "The local API is listening", "AppHost: started", "caller refused, not signed as an app that may call",
            "accepted from com.playmusiconline.PlayMusicOnline", "hello from version 0.10.0 (api 1) answered allowed", "status answered ready, 0 in the queue",
            $"split {id}\n", $"job {id}: opening", $"job {id}: failed, ", "AppHost: stopping", "AppHost: stopped after",
        })
        {
            int found = log.IndexOf(step, at, StringComparison.Ordinal);
            Assert.True(found >= 0, $"\"{step}\" is not there, or not in its place:\n{log}");
            at = found;
        }
        Assert.DoesNotContain("Secret", log);
        Assert.DoesNotContain(_temp, log);
        Assert.DoesNotContain(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), log);
    }

    [Fact]
    public async Task Only_the_window_app_keeps_a_log()
    {
        await using (var app = AppHost.Create(HostOptions.ForTests(_temp))) await app.StartAsync();
        Assert.False(File.Exists(LogPath));
        Assert.True(HostOptions.App.KeepsLog);
        Assert.False(HostOptions.Production.KeepsLog);
    }
}
