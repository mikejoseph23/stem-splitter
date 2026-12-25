#pragma warning disable xUnit1051 // every wait here has its own limit
using System.Text.Json;
using StemSplitter.Tests;
using StemSplitter.TestSupport;

namespace StemSplitter.Engine.Native.Tests.LocalApi;

/// <summary>As <see cref="RealSplitFixture"/>, but Stem Splitter is the window app itself, started by macOS (<c>tests/tools/ApprovalProbe</c>).</summary>
public sealed class RealWindowFixture : RealSplitFixture
{
    private string Log => Path.Combine(_temp, "probe.log");
    internal string[] Seen => File.Exists(Log) ? File.ReadAllLines(Log) : [];

    internal override async Task StartApp()
    {
        string bundle = Path.Combine(_temp, "ApprovalProbe.app"), contents = Path.Combine(bundle, "Contents");
        Directory.CreateDirectory(contents);
        string built = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "ApprovalProbe", "debug"));
        await Run("/bin/cp", "-Rc", built, Path.Combine(contents, "MacOS"));
        File.WriteAllText(Path.Combine(contents, "Info.plist"),
            "<plist version=\"1.0\"><dict><key>CFBundleIdentifier</key><string>net.iadev.stem-splitter.approval-probe</string><key>CFBundleExecutable</key><string>ApprovalProbe</string><key>CFBundlePackageType</key><string>APPL</string><key>NSHighResolutionCapable</key><true/></dict></plist>");
        File.WriteAllText(Path.Combine(_temp, "data", "settings.json"), "{\"firstRunDone\":true}");
        var args = new List<string> { "-n" };
        foreach (var (name, value) in new[]
        {
            ("STEM_DATA_DIR", Path.Combine(_temp, "data")), ("STEM_LIBRARY_DIR", Library), ("STEM_RECORDINGS_DIR", Path.Combine(_temp, "recordings")), ("STEM_LANGUAGE", "en"),
            ("PROBE_APP", First), ("PROBE_PLAN", "minimized:ApprovalDontAllow,as-is:ApprovalAllow"), ("PROBE_LOG", Log),
        }) args.AddRange(["--env", $"{name}={value}"]);
        await Run("/usr/bin/open", [.. args, bundle]);
        await Until(() => Seen.Length > 0 && File.Exists(Path.Combine(Library, ".api", "endpoint.json")), "the window app is ready");
    }

    internal static async Task Until(Func<bool> met, string what)
    {
        for (int i = 0; i < 600; i++)
        {
            if (met()) return;
            await Task.Delay(100);
        }
        Assert.Fail("never happened: " + what);
    }

    public override async ValueTask DisposeAsync()
    {
        if (Seen.FirstOrDefault(l => l.StartsWith("started ", StringComparison.Ordinal)) is { } started)
        {
            File.WriteAllText(Log + ".quit", "");
            try
            {
                using var app = System.Diagnostics.Process.GetProcessById(int.Parse(started[8..]));
                if (!app.WaitForExit(20_000)) app.Kill(); // ours: the probe wrote the number itself
            }
            catch (ArgumentException) { } // gone already
        }
        await base.DisposeAsync();
    }
}

/// <summary>
/// The whole way with the real window: a sandboxed app asks, the question appears over whatever is in front, and Allow lets
/// the split run. It opens windows on the screen of whoever is logged in, so it is in the hardware lane.
/// </summary>
[Hardware]
[Collection("coreml-gpu")]
public class RealApprovalTests(RealWindowFixture fixture, ITestOutputHelper output) : IClassFixture<RealWindowFixture>
{
    [Fact]
    public async Task The_window_appears_and_Allow_lets_the_split_run()
    {
        Assert.SkipWhen(fixture.Missing is not null, fixture.Missing ?? "");
        using var client = fixture.Client();
        string id = await client.Do("add short.wav A Song", "added");
        await client.Do("connect", "connected");
        static string? Approval(JsonElement answer) => answer.GetProperty("approval").GetString();
        Assert.Equal("needed", Approval(await client.Call("hello", "{\"app\":\"Test\",\"version\":\"1\",\"api\":1}")));

        Assert.Equal("denied", Approval(await client.Call("approve"))); // the main window is minimized
        Assert.Equal("allowed", Approval(await client.Call("approve")));
        foreach (string line in fixture.Seen) output.WriteLine(line);
        Assert.Equal(
            ["question visible=True active=True main=Minimized", "answer DontAllow open=0 main=Minimized"],
            fixture.Seen.Skip(1).Take(2));
        Assert.StartsWith("question visible=True active=True", fixture.Seen[3]);

        await client.Split(id);
        Assert.Equal("done", (await client.HearEnd(id)).GetProperty("state").GetString());
        string[] read = (await client.Do("read " + id, "read")).Split(' ');
        Assert.True(int.Parse(read[2]) > 3000, "the stems are silent");
    }
}
