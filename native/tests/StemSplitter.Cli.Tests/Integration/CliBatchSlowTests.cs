#pragma warning disable xUnit1051 // slow tests: a cancelled test run is handled by the process timeouts
using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using StemSplitter.Core.Library;
using StemSplitter.Tests;

namespace StemSplitter.Cli.Tests.Integration;

/// <summary>
/// The batch verbs as a user runs them: the built <c>stem-splitter</c> as its own process, the native engine, real
/// <c>ffmpeg</c>, a library in a temp folder. One split of the first test track is shared by the checks below.
/// </summary>
[Slow]
[Collection("m12-native")]
public class CliBatchSlowTests(IntegrationEnvironment env, ITestOutputHelper output)
{
    private static readonly string[] Stems = { "drums", "bass", "other", "vocals" };
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(5);

    /// <summary>A split nobody ran yet, memoized: the first test to ask runs it, the others read the same result.</summary>
    private sealed record SplitRun(string Library, string Output, string Id, string Title, string[] Files, double Seconds);

    private static readonly SemaphoreSlim OnceGate = new(1, 1);
    private static SplitRun? _once;

    private async Task<SplitRun> SplitFirstTrack()
    {
        await OnceGate.WaitAsync();
        try
        {
            if (_once is not null) return _once;
            string library = env.NewFolder("lib"), outDir = env.NewFolder("out");
            var run = await CliProcess.RunAsync(library, env.DataRoot, Long, "split", Where.TestTrack(1), "-o", outDir, "--json");
            Assert.True(run.Exit == 0, $"split exited {run.Exit}\n{run.Err}\n{run.Out}");
            using var json = JsonDocument.Parse(run.Out);
            var root = json.RootElement;
            Measurements.Record(output, $"split 1.m4a (process, native engine, whole run including start-up): {Measurements.Seconds(run.Seconds)}");
            return _once = new SplitRun(
                library, outDir, root.GetProperty("trackId").GetString()!, root.GetProperty("title").GetString()!,
                root.GetProperty("files").EnumerateArray().Select(f => f.GetString()!).ToArray(), run.Seconds);
        }
        finally { OnceGate.Release(); }
    }

    /// <summary>A 16-bit PCM WAV: its format fields and its samples.</summary>
    private static (int Channels, int Rate, short[] Samples) ReadWav(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(bytes, 8, 4));
        int pos = 12, channels = 0, rate = 0, bits = 0;
        while (pos + 8 <= bytes.Length)
        {
            string id = System.Text.Encoding.ASCII.GetString(bytes, pos, 4);
            int size = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(pos + 4));
            if (id == "fmt ")
            {
                channels = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(pos + 10));
                rate = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(pos + 12));
                bits = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(pos + 22));
            }
            else if (id == "data")
            {
                Assert.Equal(16, bits);
                var samples = new short[size / 2];
                for (int i = 0; i < samples.Length; i++) samples[i] = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(pos + 8 + i * 2));
                return (channels, rate, samples);
            }
            pos += 8 + size + (size & 1);
        }
        throw new InvalidDataException(path + " has no data chunk");
    }

    private static double ProbeSeconds(string file)
    {
        var psi = new ProcessStartInfo("ffprobe") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string a in new[] { "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", file }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string text = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return double.Parse(text.Trim(), System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task Split_writes_four_stems_of_the_length_of_the_track()
    {
        var run = await SplitFirstTrack();
        Assert.Equal(4, run.Files.Length);
        Assert.Equal(Stems, run.Files.Select(f => Path.GetFileNameWithoutExtension(f)));
        Assert.All(run.Files, f => Assert.Equal(Path.Combine(run.Output, "1"), Path.GetDirectoryName(f)));

        using var library = new StemLibrary(run.Library);
        var info = library.Info(run.Id);
        Assert.True(info.Complete);
        Assert.Equal(Stems, info.Sources);

        // The length is ffprobe's, read from the file independently of the code under test (decoding rounds to a few samples).
        double seconds = ProbeSeconds(Where.TestTrack(1));
        Assert.InRange(info.NumSamples / 44100.0, seconds - 0.05, seconds + 0.05);

        foreach (string file in run.Files)
        {
            var (channels, rate, samples) = ReadWav(file);
            Assert.Equal(2, channels);
            Assert.Equal(44100, rate);
            Assert.Equal(info.NumSamples * 2, samples.Length);
            Assert.Contains(samples, s => Math.Abs(s) > 1000); // a real stem, not silence
        }
    }

    [Fact]
    public async Task Export_of_the_cached_track_matches_the_library_sample_for_sample()
    {
        var run = await SplitFirstTrack();
        string outDir = env.NewFolder("export");
        var export = await CliProcess.RunAsync(run.Library, env.DataRoot, Long, "export", run.Id, "-o", outDir, "--json");
        Assert.True(export.Exit == 0, $"export exited {export.Exit}\n{export.Err}\n{export.Out}");
        using var json = JsonDocument.Parse(export.Out);
        var files = json.RootElement.GetProperty("files").EnumerateArray().Select(f => f.GetString()!).ToArray();
        Assert.Equal(4, files.Length);
        Measurements.Record(output, $"export of the cached track (process): {Measurements.Seconds(export.Seconds)}");

        using var library = new StemLibrary(run.Library);
        for (int s = 0; s < Stems.Length; s++)
        {
            Assert.Equal(Stems[s], Path.GetFileNameWithoutExtension(files[s]));
            var (_, _, wav) = ReadWav(files[s]);
            long at = 0;
            foreach (var block in library.ReadStemBlocks(run.Id, Stems[s]))
            {
                var span = block.Span;
                for (int i = 0; i < span.Length; i++, at++)
                    Assert.True(wav[at] == Int16Pcm.ToInt16(span[i]), $"{Stems[s]} sample {at}: the file has {wav[at]}, the library {Int16Pcm.ToInt16(span[i])}"); // the library keeps int16; the WAV is those same values
            }
            Assert.Equal(wav.Length, at);
            // And it is the same file the split wrote.
            Assert.Equal(File.ReadAllBytes(run.Files[s]), File.ReadAllBytes(files[s]));
        }
    }

    [Fact]
    public async Task Library_list_json_is_what_the_python_server_returns_for_the_same_root()
    {
        var first = await SplitFirstTrack();
        // A second track in a copy of the library root, so the list has more than one row and an order to compare.
        string library = env.NewFolder("lib-both");
        CopyDirectory(first.Library, library);
        var second = await CliProcess.RunAsync(library, env.DataRoot, Long, "split", Where.TestTrack(2), "-o", env.NewFolder("out"), "--json");
        Assert.True(second.Exit == 0, $"split of the second track exited {second.Exit}\n{second.Err}");

        var list = await CliProcess.RunAsync(library, env.DataRoot, Long, "library", "list", "--json");
        Assert.True(list.Exit == 0, list.Err);
        var native = JsonDocument.Parse(list.Out).RootElement.GetProperty("tracks").EnumerateArray().ToList();
        Assert.Equal(2, native.Count);

        var python = await PythonTracks(library);
        Assert.Equal(native.Select(t => t.GetProperty("id").GetString()), python.Select(t => t.GetProperty("id").GetString()));

        var missing = new SortedSet<string>();
        for (int i = 0; i < native.Count; i++)
        {
            // Every field the CLI reports is the Python server's value, byte for byte once parsed.
            foreach (var property in native[i].EnumerateObject())
            {
                if (property.Name is "kind" or "used") continue; // the native list's additions: the library's kind and last-used time
                Assert.True(python[i].TryGetProperty(property.Name, out var other), $"the Python server has no \"{property.Name}\"");
                Assert.True(JsonEquals(property.Value, other), $"track {i} \"{property.Name}\": the CLI says {property.Value}, the Python server {other}");
            }
            foreach (var property in python[i].EnumerateObject())
                if (!native[i].TryGetProperty(property.Name, out _)) missing.Add(property.Name);
        }
        // The web contract's TrackInfo also has "channels". The command wire (CommandTypes.TrackWire) leaves it out: reported in
        // the M12 summary. Any other field the Python server sends that the CLI does not is a new difference and fails here.
        Assert.Equal(new[] { "channels" }, missing);
    }

    private static bool JsonEquals(JsonElement a, JsonElement b)
    {
        if (a.ValueKind != b.ValueKind) return false;
        return a.ValueKind switch
        {
            JsonValueKind.Array => a.GetArrayLength() == b.GetArrayLength() && a.EnumerateArray().Zip(b.EnumerateArray()).All(p => JsonEquals(p.First, p.Second)),
            JsonValueKind.Number => Math.Abs(a.GetDouble() - b.GetDouble()) <= 1e-9 * Math.Max(1, Math.Abs(a.GetDouble())),
            JsonValueKind.String => a.GetString() == b.GetString(),
            _ => a.GetRawText() == b.GetRawText(),
        };
    }

    private static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        foreach (string dir in Directory.GetDirectories(from)) CopyDirectory(dir, Path.Combine(to, Path.GetFileName(dir)));
    }

    /// <summary>Starts the Python server (instant fake separator: only the listing is under test) on a free port and returns its <c>GET /api/tracks</c>.</summary>
    private static async Task<List<JsonElement>> PythonTracks(string library)
    {
        Assert.True(File.Exists(Where.StemPlayer), $"{Where.StemPlayer} is missing; create the repo venv first");
        int port = FreePort();
        Assert.NotEqual(8377, port);
        var psi = new ProcessStartInfo(Where.StemPlayer) { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Where.Repo };
        foreach (string a in new[] { "--port", port.ToString(), "--cache-dir", library, "--fake", "--no-browser" }) psi.ArgumentList.Add(a);
        using var server = Process.Start(psi)!;
        var stdout = server.StandardOutput.ReadToEndAsync();
        var stderr = server.StandardError.ReadToEndAsync();
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = TimeSpan.FromSeconds(10) };
            var watch = Stopwatch.StartNew();
            while (true)
            {
                try { if ((await http.GetAsync("api/health")).IsSuccessStatusCode) break; }
                catch (HttpRequestException) { }
                catch (TaskCanceledException) { }
                if (server.HasExited || watch.Elapsed > TimeSpan.FromSeconds(90))
                {
                    if (!server.HasExited) server.Kill(entireProcessTree: true);
                    Assert.Fail($"the Python server did not come up on port {port}\n{await stdout}\n{await stderr}");
                }
                await Task.Delay(200);
            }
            return JsonDocument.Parse(await http.GetStringAsync("api/tracks")).RootElement.EnumerateArray().Select(e => e.Clone()).ToList();
        }
        finally
        {
            if (!server.HasExited) server.Kill(entireProcessTree: true);
            await server.WaitForExitAsync();
        }
    }

    private static int FreePort()
    {
        var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
