#pragma warning disable xUnit1051 // every wait here has its own limit
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using StemSplitter.Core.Library;
using StemSplitter.Core.LocalApi;
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;
using StemSplitter.Hosting;
using StemSplitter.Platform.Mac.Api;
using StemSplitter.Tests;

namespace StemSplitter.Engine.Native.Tests.LocalApi;

/// <summary>
/// One Stem Splitter on temporary folders with the real model, and two signed programs that ask it for splits as Play Music
/// Online does. The first runs in the sandbox. Everything slow is made at the same time.
/// </summary>
/// <remarks>
/// The sandboxed program has Play Music Online's entitlements that matter here, except one: PMO reaches the library through
/// the Music folder, and this one through an exception for the temporary folder, so nothing is written into the real Music
/// folder. It has an identifier of its own (see <c>MacCallerSigningTests</c>).
/// </remarks>
public class RealSplitFixture : IAsyncLifetime
{
    private const string Certificate = "Developer ID Application: INTERAPP DEVELOPMENT, INC. (UU626VCLYW)";
    internal const string First = "net.iadev.stem-splitter.api-test", Second = "net.iadev.stem-splitter.api-test-two";
    internal static readonly string[] Clips = ["short.wav", "leave.wav", "cancel.wav", "shared.wav", "delete.wav", "restart.wav"];

    // /var is a link; the sandbox wants the real place.
    protected readonly string _temp = "/private" + Directory.CreateTempSubdirectory("stem-api-real").FullName;
    private readonly List<ClientApp> _clients = new();

    internal string? Missing { get; private set; }
    internal string Library => Path.Combine(_temp, "library");
    internal string ClipPath(string name) => Path.Combine(_temp, name);
    internal AllowingPrompt Prompt { get; } = new();
    internal AppHost App { get; private set; } = null!;

    internal sealed class AllowingPrompt : IApprovalPrompt
    {
        public List<string> Asked { get; } = new();
        public Task<ApprovalAnswer> AskAsync(ApiCaller app, string? movesTo, CancellationToken close)
        {
            lock (Asked) Asked.Add(app.Id);
            return Task.FromResult(ApprovalAnswer.Allow);
        }
    }

    public async ValueTask InitializeAsync()
    {
        if (!OperatingSystem.IsMacOS()) { Missing = "needs a Mac"; return; }
        if (!(await Run("/usr/bin/security", "find-identity", "-v", "-p", "codesigning")).Contains(Certificate, StringComparison.Ordinal))
        {
            Missing = "this Mac doesn't have the certificate";
            return;
        }
        Directory.CreateDirectory(Library);
        var clips = Task.WhenAll(Clips.Select((name, i) => Task.Run(() => WriteClip(ClipPath(name), name == "short.wav" ? 12 : 150, i + 1))));
        var program = Run("/usr/bin/swiftc", "-O", "-o", Path.Combine(_temp, "client"), Path.Combine(NativeTestModel.NativeDir, "tests", "StemSplitter.Engine.Native.Tests", "LocalApi", "client.swift"));
        await Task.WhenAll(InstallModel(), Task.Run(async () =>
        {
            await Task.WhenAll(clips, program);
            await Task.WhenAll(Bundle(First, sandboxed: true), Bundle(Second, sandboxed: false));
        }));
        await StartApp();
    }

    private HostOptions Options => new()
    {
        FakeAudioDevice = true,
        SharedLibraryRoot = Library,
        DataRoot = Path.Combine(_temp, "data"),
        RecordingsRoot = Path.Combine(_temp, "recordings"),
        ApprovalPrompt = _ => Prompt,
        LocalApiTransport = new LoopbackTransport(Path.Combine(Library, ".api"),
            new MacCallerCheck(() => true, MacCallerRule.Released(First, "First"), MacCallerRule.Released(Second, "Second")).Check, Capability.Yes),
    };

    private async Task InstallModel()
    {
        await NativeTestModel.EnsureExportedAsync();
        string models = Path.Combine(_temp, "data", "models");
        Directory.CreateDirectory(models);
        File.Copy(Path.Combine(NativeTestModel.ExportDataRoot, "models", "manifest.json"), Path.Combine(models, "manifest.json"));
        await using var host = StemSplitterHost.Create(Options);
        await host.Get<ModelStore>().InstallAsync(DefaultManifest.DefaultModelId);
    }

    /// <summary>Starts Stem Splitter as its window does.</summary>
    internal virtual async Task StartApp()
    {
        App = AppHost.Create(Options);
        await App.StartWithControlAsync();
        Assert.Null(App.ModelProblem);
        Assert.True(App.Api.Status.Supported, App.Api.Status.Reason);
    }

    private async Task Bundle(string identifier, bool sandboxed)
    {
        string bundle = Path.Combine(_temp, identifier + ".app"), contents = Path.Combine(bundle, "Contents");
        Directory.CreateDirectory(Path.Combine(contents, "MacOS"));
        Directory.CreateDirectory(Path.Combine(contents, "Resources"));
        File.Copy(Path.Combine(_temp, "client"), Path.Combine(contents, "MacOS", "client"));
        foreach (string clip in Clips) File.Copy(ClipPath(clip), Path.Combine(contents, "Resources", clip));
        File.WriteAllText(Path.Combine(contents, "Info.plist"),
            $"<plist version=\"1.0\"><dict><key>CFBundleIdentifier</key><string>{identifier}</string><key>CFBundleExecutable</key><string>client</string><key>CFBundlePackageType</key><string>APPL</string></dict></plist>");
        string entitlements = Path.Combine(_temp, identifier + ".entitlements");
        File.WriteAllText(entitlements, "<plist version=\"1.0\"><dict>" + (!sandboxed ? "" : string.Concat(
            new[] { "app-sandbox", "network.client", "network.server", "files.user-selected.read-write", "files.bookmarks.app-scope" }.Select(e => $"<key>com.apple.security.{e}</key><true/>"))
            + $"<key>com.apple.security.temporary-exception.files.absolute-path.read-write</key><array><string>{Library}/</string></array>") + "</dict></plist>");
        await Run("/usr/bin/codesign", "--force", "--timestamp=none", "--options", "runtime", "--entitlements", entitlements, "--sign", Certificate, bundle);
    }

    internal ClientApp Client(string identifier = First)
    {
        var client = new ClientApp(Path.Combine(_temp, identifier + ".app", "Contents", "MacOS", "client"), Library);
        _clients.Add(client);
        return client;
    }

    /// <summary>Something like music: a bass line, a chord and a drum, different for every seed.</summary>
    private static void WriteClip(string path, int seconds, int seed)
    {
        const int rate = 44100;
        int frames = seconds * rate;
        var random = new Random(seed);
        using var w = new BinaryWriter(File.Create(path));
        w.Write("RIFF"u8); w.Write(36 + frames * 4); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)2);
        w.Write(rate); w.Write(rate * 4); w.Write((short)4); w.Write((short)16); w.Write("data"u8); w.Write(frames * 4);
        double root = 55 * Math.Pow(2, seed / 12.0);
        for (int i = 0; i < frames; i++)
        {
            double t = (double)i / rate, beat = t * 2 % 1;
            double bass = 0.25 * Math.Sin(2 * Math.PI * root * t) * Math.Exp(-2 * beat);
            double chord = 0.06 * (Math.Sin(2 * Math.PI * root * 4 * t) + Math.Sin(2 * Math.PI * root * 5 * t) + Math.Sin(2 * Math.PI * root * 6 * t));
            double drum = 0.3 * (random.NextDouble() * 2 - 1) * Math.Exp(-30 * beat);
            short left = (short)(32000 * (bass + chord + drum)), right = (short)(32000 * (bass + chord * 0.7 + drum));
            w.Write(left); w.Write(right);
        }
    }

    internal static async Task<string> Run(string program, params string[] args)
    {
        var info = new ProcessStartInfo(program) { RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (string a in args) info.ArgumentList.Add(a);
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        try { await process.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException) { process.Kill(); throw new TimeoutException(program); }
        Assert.True(process.ExitCode == 0, program + ": " + await error);
        return await output;
    }

    public virtual async ValueTask DisposeAsync()
    {
        foreach (var client in _clients) client.Dispose();
        if (App is not null) await App.DisposeAsync();
        try { Directory.Delete(_temp, recursive: true); }
        catch (IOException) { }
    }
}

/// <summary>The client program, driven by lines.</summary>
internal sealed class ClientApp : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(90);
    private readonly Process _process;
    private readonly Channel<string> _lines = Channel.CreateUnbounded<string>();
    private int _id;
    private bool _gone;

    public ClientApp(string program, string library)
    {
        var info = new ProcessStartInfo(program, [library]) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false) };
        _process = Process.Start(info)!;
        _process.OutputDataReceived += (_, e) => { if (e.Data is not null) _lines.Writer.TryWrite(e.Data); else _lines.Writer.TryComplete(); };
        _process.ErrorDataReceived += (_, _) => { };
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
    }

    /// <summary>Every progress message, in order, also those passed over while waiting for something else.</summary>
    public List<JsonElement> Progress { get; } = new();

    private async Task<string> Line()
    {
        using var limit = new CancellationTokenSource(Patience);
        string line = await _lines.Reader.ReadAsync(limit.Token);
        if (line.Contains("\"method\":\"progress\"", StringComparison.Ordinal)) Progress.Add(JsonDocument.Parse(line).RootElement.GetProperty("params").Clone());
        return line;
    }

    /// <summary>Gives an order and returns the rest of the answer that begins with <paramref name="answer"/>.</summary>
    public async Task<string> Do(string order, string answer)
    {
        await _process.StandardInput.WriteLineAsync(order);
        return await Until(answer);
    }

    public async Task<string> Until(string answer)
    {
        while (true)
        {
            string line = await Line();
            Assert.False(line.StartsWith("error", StringComparison.Ordinal), line);
            if (line.StartsWith(answer, StringComparison.Ordinal)) return line[answer.Length..].Trim();
        }
    }

    public async Task<JsonElement> Call(string method, string parameters = "{}")
    {
        int id = ++_id;
        await _process.StandardInput.WriteLineAsync($"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"method\":\"{method}\",\"params\":{parameters}}}");
        while (true)
        {
            string line = await Line();
            if (!line.StartsWith('{')) Assert.Fail(line);
            var json = JsonDocument.Parse(line).RootElement;
            if (!json.TryGetProperty("id", out var answered) || answered.ValueKind != JsonValueKind.Number || answered.GetInt32() != id) continue;
            Assert.True(json.TryGetProperty("result", out var result), line);
            return result.Clone();
        }
    }

    public Task<JsonElement> Split(string song) => Call("split", $"{{\"song\":\"{song}\"}}");
    public Task<JsonElement> Cancel(string song) => Call("cancel", $"{{\"song\":\"{song}\"}}");

    /// <summary>Connects, says hello and, if need be, asks to be allowed. Returns what hello said about that.</summary>
    public async Task<string> Connect()
    {
        await Do("connect", "connected");
        string approval = (await Call("hello", "{\"app\":\"Test\",\"version\":\"1\",\"api\":1}")).GetProperty("approval").GetString()!;
        if (approval != "allowed") Assert.Equal("allowed", (await Call("approve")).GetProperty("approval").GetString());
        return approval;
    }

    /// <summary>Waits for a progress message about a song, looking at those already here first.</summary>
    public async Task<JsonElement> Hear(string song, Func<string, int, int, bool> wanted)
    {
        for (int i = 0; ; i++)
        {
            while (i >= Progress.Count) await Line();
            var p = Progress[i];
            if (p.GetProperty("song").GetString() == song && wanted(p.GetProperty("state").GetString()!, p.GetProperty("ready").GetInt32(), p.GetProperty("total").GetInt32())) return p;
        }
    }

    public Task<JsonElement> HearMiddle(string song) => Hear(song, (state, ready, total) => state == "splitting" && ready >= 2 && ready < total - 3);
    public Task<JsonElement> HearEnd(string song) => Hear(song, (state, _, _) => state is "done" or "stopped" or "failed");

    /// <summary>The app is gone from one moment to the next.</summary>
    public void Dispose()
    {
        if (_gone) return;
        _gone = true;
        try { _process.Kill(); } catch (InvalidOperationException) { }
        _process.WaitForExit(5000);
        _process.Dispose();
    }
}

/// <summary>The whole way: a sandboxed app adds a song and gets it split by the real model.</summary>
[Slow]
[Collection("coreml-gpu")]
public class RealSplitTests(RealSplitFixture fixture, ITestOutputHelper output) : IClassFixture<RealSplitFixture>
{
    private StemLibrary Library => fixture.App.Library;

    private void NeedEverything() => Assert.SkipWhen(fixture.Missing is not null, fixture.Missing ?? "");

    private static string State(JsonElement e) => e.GetProperty("state").GetString()!;
    private static int Ready(JsonElement e) => e.GetProperty("ready").GetInt32();
    private static int Total(JsonElement e) => e.GetProperty("total").GetInt32();

    [Fact]
    public async Task A_sandboxed_app_adds_a_song_and_gets_its_stems()
    {
        NeedEverything();
        using var client = fixture.Client();
        string id = await client.Do("add short.wav A Song", "added");
        await client.Connect();
        Assert.Contains(RealSplitFixture.First, fixture.Prompt.Asked);
        Assert.True((await client.Call("status")).GetProperty("ready").GetBoolean());
        Assert.Contains(State(await client.Split(id)), new[] { "queued", "splitting" });
        var end = await client.HearEnd(id);
        Assert.Equal("done", State(end));
        Assert.Equal(Total(end), Ready(end));

        string[] read = (await client.Do("read " + id, "read")).Split(' '); // from inside the sandbox
        Assert.Equal($"{Total(end)}/{Total(end)}", read[0]);
        Assert.Equal(12L * 44100 * 4 * 2 * 2, long.Parse(read[1]));
        Assert.True(int.Parse(read[2]) > 3000, "the stems are silent");

        double likeness = Likeness(id, fixture.ClipPath("short.wav"));
        output.WriteLine($"the stems together against the song: {likeness:0.000}");
        Assert.True(likeness > 0.9, $"the stems don't add up to the song: {likeness:0.000}");
        Assert.Equal("done", State(await client.Split(id)));
    }

    /// <summary>How alike the sum of the stems and the original are (correlation of the left channels).</summary>
    private double Likeness(string id, string clip)
    {
        var info = Library.Info(id);
        byte[] wav = File.ReadAllBytes(clip);
        double xy = 0, xx = 0, yy = 0;
        for (int c = 0; c < info.NumChunks; c++)
        {
            var (start, _) = Library.ChunkBounds(id, c);
            int n = Library.ChunkLength(id, c);
            var chunk = new float[info.Sources.Count * 2 * n];
            Library.ReadChunk(id, c, chunk);
            for (int i = 0; i < n; i++)
            {
                double sum = 0;
                for (int s = 0; s < info.Sources.Count; s++) sum += chunk[s * 2 * n + i];
                double mix = BitConverter.ToInt16(wav, 44 + (int)(start + i) * 4) / 32768.0;
                xy += sum * mix; xx += sum * sum; yy += mix * mix;
            }
        }
        return xy / Math.Sqrt(xx * yy);
    }

    [Fact]
    public async Task A_split_goes_on_when_the_app_that_asked_is_gone_and_is_heard_again_after_asking_again()
    {
        NeedEverything();
        string id;
        int before;
        using (var client = fixture.Client())
        {
            id = await client.Do("add leave.wav Leave", "added");
            await client.Connect();
            await client.Split(id);
            before = Ready(await client.HearMiddle(id));
        }
        await Task.Delay(300);
        Assert.True(Library.Info(id).ReadyCount > before, "the split stopped with the app");

        using var back = fixture.Client();
        Assert.Equal("allowed", await back.Connect()); // not asked again
        var asked = await back.Split(id);
        Assert.True(Ready(asked) > before);
        if (State(asked) != "done") Assert.Equal("done", State(await back.HearEnd(id)));
        Assert.True(Library.IsComplete(id));
    }

    [Fact]
    public async Task Cancel_stops_after_the_chunk_in_hand_and_asking_again_finishes_the_rest()
    {
        NeedEverything();
        using var client = fixture.Client();
        string id = await client.Do("add cancel.wav Cancel", "added");
        await client.Connect();
        await client.Split(id);
        await client.HearMiddle(id);
        var cancelled = await client.Cancel(id);
        Assert.Equal("stopped", State(cancelled));
        Assert.True(Ready(cancelled) < Total(cancelled));
        await Task.Delay(700);
        Assert.InRange(Library.Info(id).ReadyCount, Ready(cancelled), Ready(cancelled) + 1);
        Assert.Equal(0, (await client.Call("status")).GetProperty("queue").GetArrayLength());

        client.Progress.Clear();
        Assert.True(Ready(await client.Split(id)) >= Ready(cancelled)); // the finished chunks stay
        Assert.Equal("done", State(await client.HearEnd(id)));
    }

    [Fact]
    public async Task One_song_wanted_by_two_apps_and_the_person_is_split_once_and_goes_on_until_nobody_wants_it()
    {
        NeedEverything();
        using var first = fixture.Client();
        using var second = fixture.Client(RealSplitFixture.Second);
        string id = await first.Do("add shared.wav Shared", "added");
        await Task.WhenAll(first.Connect(), second.Connect());
        await Task.WhenAll(first.Split(id), second.Split(id));
        await Task.WhenAll(first.HearMiddle(id), second.Hear(id, (state, ready, _) => state == "splitting" && ready > 0));
        Assert.Equal("splitting", State(await first.Cancel(id)));
        var opened = fixture.App.Jobs.SubmitAsync(fixture.ClipPath("shared.wav")); // the person opens the same file
        Assert.Equal(id, (await opened).Id);
        Assert.Equal("splitting", State(await second.Cancel(id)));
        Assert.True(fixture.App.Jobs.WaitIdle(TimeSpan.FromSeconds(90)));
        Assert.True(Library.IsComplete(id));
        foreach (var client in new[] { first, second })
        {
            Assert.Equal("done", State(await client.Split(id)));
            Assert.DoesNotContain(client.Progress, p => State(p) is "done" or "stopped" or "failed"); // both had taken it back
        }
    }

    [Fact]
    public async Task Deleting_the_song_in_the_middle_ends_the_split()
    {
        NeedEverything();
        using var client = fixture.Client();
        string id = await client.Do("add delete.wav Delete", "added");
        await client.Connect();
        await client.Split(id);
        await client.HearMiddle(id);
        await client.Do("delete " + id, "deleted");
        var end = await client.HearEnd(id);
        Assert.Equal("failed", State(end));
        Assert.Equal("song_not_found", end.GetProperty("error").GetProperty("data").GetProperty("reason").GetString());
        Assert.True((await client.Call("status")).GetProperty("ready").GetBoolean());
        Assert.False(Library.IsPresent(id));
    }

    [Fact]
    public async Task Stem_Splitter_stopped_in_the_middle_and_started_again_goes_on_where_it_was()
    {
        NeedEverything();
        using var client = fixture.Client();
        string id = await client.Do("add restart.wav Restart", "added");
        await client.Connect();
        await client.Split(id);
        int before = Ready(await client.HearMiddle(id));
        await fixture.App.DisposeAsync();
        await client.Until("closed");
        Assert.False(File.Exists(Path.Combine(fixture.Library, ".api", "endpoint.json")));

        await fixture.StartApp();
        int kept = Library.Info(id).ReadyCount;
        Assert.InRange(kept, before, Library.Info(id).NumChunks - 1);
        int asked = fixture.Prompt.Asked.Count;
        Assert.Equal("allowed", await client.Connect());
        Assert.Equal(asked, fixture.Prompt.Asked.Count);
        client.Progress.Clear();
        Assert.True(Ready(await client.Split(id)) >= kept);
        Assert.Equal("done", State(await client.HearEnd(id)));
    }
}
