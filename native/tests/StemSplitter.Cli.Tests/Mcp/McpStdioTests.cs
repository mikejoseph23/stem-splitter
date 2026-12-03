#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using StemSplitter.Core.Commands;

namespace StemSplitter.Cli.Tests.Mcp;

/// <summary>
/// The real <c>stem-splitter mcp</c> process, driven by hand over its stdin and stdout, to prove that stdout carries
/// protocol messages and nothing else (a stray line there breaks every client). The process gets a temp library and data
/// folder through the environment, so the owner's library and running app are never touched.
/// </summary>
public class McpStdioTests : IDisposable
{
    private readonly CliTestRig _rig = new();

    public void Dispose() => _rig.Dispose();

    /// <summary>
    /// How to start the CLI: the dotnet host running the dll built beside this assembly (the Mac and a dev checkout), or,
    /// where there is no dotnet (the Windows lane publishes the tests self-contained and the CLI beside them), the
    /// <c>stem-splitter</c> program in this assembly's own folder.
    /// </summary>
    private static ProcessStartInfo Launch()
    {
        var testBin = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        string dll = Path.Combine(testBin.Parent!.Parent!.FullName, "StemSplitter.Cli", testBin.Name, "stem-splitter.dll"); // artifacts/bin/<project>/<configuration>/
        string? fromEnv = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        // .../dotnet/shared/Microsoft.NETCore.App/<version>/ is three folders below the dotnet executable.
        string root = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));
        string host = !string.IsNullOrEmpty(fromEnv) && File.Exists(fromEnv) ? fromEnv : Path.Combine(root, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        ProcessStartInfo info;
        if (File.Exists(host) && File.Exists(dll))
        {
            info = new ProcessStartInfo(host);
            info.ArgumentList.Add(dll);
        }
        else
        {
            string program = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "stem-splitter.exe" : "stem-splitter");
            Assert.True(File.Exists(program), $"The CLI was not built at {dll} and there is no {program}.");
            info = new ProcessStartInfo(program);
        }
        info.RedirectStandardInput = true;
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        return info;
    }

    [Fact]
    public async Task Stdout_carries_only_protocol_messages_and_the_tools_work_over_it()
    {
        var info = Launch();
        info.ArgumentList.Add("mcp");
        info.Environment["STEM_CACHE_DIR"] = Path.Combine(_rig.Temp, "library");
        info.Environment["STEM_DATA_DIR"] = Path.Combine(_rig.Temp, "data");
        info.WorkingDirectory = _rig.Temp;

        using var process = Process.Start(info)!;
        var stdout = new List<string>();
        var stderr = new List<string>();
        var outPump = Task.Run(async () => { while (await process.StandardOutput.ReadLineAsync() is { } line) lock (stdout) stdout.Add(line); });
        var errPump = Task.Run(async () => { while (await process.StandardError.ReadLineAsync() is { } line) lock (stderr) stderr.Add(line); });

        async Task Send(string json) { await process.StandardInput.WriteLineAsync(json); await process.StandardInput.FlushAsync(); }
        async Task<JsonDocument> Reply(int id)
        {
            var deadline = DateTime.UtcNow.AddSeconds(60);
            while (DateTime.UtcNow < deadline)
            {
                lock (stdout)
                    foreach (string line in stdout)
                    {
                        var doc = JsonDocument.Parse(line);
                        if (doc.RootElement.TryGetProperty("id", out var got) && got.ValueKind == JsonValueKind.Number && got.GetInt32() == id) return doc;
                    }
                await Task.Delay(50);
            }
            throw new TimeoutException($"No reply to request {id}. stdout: {string.Join(" | ", stdout)} stderr: {string.Join(" | ", stderr)}");
        }

        try
        {
            await Send("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""");
            using (var init = await Reply(1))
                Assert.Equal("stem-splitter", init.RootElement.GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString());
            await Send("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");

            await Send("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
            using (var list = await Reply(2))
            {
                var names = list.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()).Order().ToArray();
                Assert.Equal(CommandCatalog.All.Select(s => s.Name.Replace('.', '_')).Order(), names);
            }

            await Send("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"library_list","arguments":{}}}""");
            using (var call = await Reply(3))
            {
                var result = call.RootElement.GetProperty("result");
                Assert.False(result.TryGetProperty("isError", out var e) && e.GetBoolean());
                using var inner = JsonDocument.Parse(result.GetProperty("content")[0].GetProperty("text").GetString()!);
                Assert.Empty(inner.RootElement.GetProperty("tracks").EnumerateArray());
            }

            await Send("""{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"status","arguments":{}}}""");
            using (var call = await Reply(4))
            {
                var result = call.RootElement.GetProperty("result");
                Assert.True(result.GetProperty("isError").GetBoolean());
                Assert.Contains("stem-splitter host", result.GetProperty("content")[0].GetProperty("text").GetString());
            }
        }
        finally
        {
            process.StandardInput.Close(); // the client going away is how a stdio server is told to stop
            if (!process.WaitForExit(20_000)) process.Kill(entireProcessTree: true);
            await Task.WhenAll(outPump, errPump).WaitAsync(TimeSpan.FromSeconds(10));
        }

        string[] lines;
        lock (stdout) lines = stdout.ToArray();
        Assert.NotEmpty(lines);
        foreach (string line in lines)
        {
            using var doc = JsonDocument.Parse(line); // a line that is not JSON throws here: that is the failure
            Assert.Equal("2.0", doc.RootElement.GetProperty("jsonrpc").GetString());
        }
        Assert.True(process.HasExited);
        lock (stderr) Assert.Contains(stderr, l => l.Contains("MCP server started")); // the log went to stderr
        Assert.Contains("MCP server started", File.ReadAllText(Path.Combine(_rig.Temp, "data", "logs", "mcp.log")));
    }
}
