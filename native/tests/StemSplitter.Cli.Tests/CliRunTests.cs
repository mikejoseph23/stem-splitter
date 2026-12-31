#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Buffers.Binary;
using System.Text.Json;
using StemSplitter.Cli;
using StemSplitter.Hosting;
using StemSplitter.Tests;

namespace StemSplitter.Cli.Tests;

/// <summary>Whole command lines, run in this process against a host built with fakes on a temp folder.</summary>
public class CliRunTests : IDisposable
{
    private readonly CliTestRig _rig = new();

    public void Dispose() => _rig.Dispose();

    [Fact]
    public async Task Library_list_prints_a_table_or_the_JSON_the_UI_reads()
    {
        var (exit, output, _) = await _rig.Run("library", "list");
        Assert.Equal(0, exit);
        Assert.Equal("The library is empty.", output.Trim());

        string id = _rig.MakeTrack("my song");
        (exit, output, _) = await _rig.Run("library", "list");
        Assert.Equal(0, exit);
        Assert.Contains(id, output);
        Assert.Contains("my song", output);
        Assert.Contains("1/1", output); // parts separated

        (exit, output, _) = await _rig.Run("library", "list", "--json");
        Assert.Equal(0, exit);
        using var json = CliTestRig.Parse(output);
        var track = json.RootElement.GetProperty("tracks")[0];
        Assert.Equal(id, track.GetProperty("id").GetString());
        Assert.Equal("my song", track.GetProperty("title").GetString());
        Assert.Equal(441_000, track.GetProperty("num_samples").GetInt32()); // the web contract's names
        Assert.True(track.GetProperty("complete").GetBoolean());
    }

    [Fact]
    public async Task A_failed_command_exits_non_zero_with_the_sentence_on_stderr_or_as_JSON_on_stdout()
    {
        var (exit, output, error) = await _rig.Run("library", "info", "nope");
        Assert.Equal(CliApp.Failed, exit);
        Assert.Empty(output);
        Assert.StartsWith("Error: There is no track \"nope\"", error);

        (exit, output, error) = await _rig.Run("library", "info", "nope", "--json");
        Assert.Equal(CliApp.Failed, exit);
        using var json = CliTestRig.Parse(output);
        Assert.Contains("There is no track", json.RootElement.GetProperty("error").GetString());
        Assert.Empty(error);
    }

    [Fact]
    public async Task A_remote_command_with_no_host_exits_non_zero_with_the_documented_sentence()
    {
        foreach (string[] line in new[] { new[] { "status" }, new[] { "play" }, new[] { "stem", "mute", "bass", "on" }, new[] { "settings", "get" } })
        {
            var (exit, output, error) = await _rig.Run(line);
            Assert.Equal(CliApp.Failed, exit);
            Assert.Empty(output);
            Assert.Equal("Error: " + StemSplitter.Core.Commands.CommandCatalog.NoHostSentence, error.Trim());
        }
    }

    [Fact]
    public async Task Doctor_prints_one_line_per_check_and_the_same_in_JSON()
    {
        var (exit, output, _) = await _rig.Run("doctor");
        Assert.Equal(0, exit);
        foreach (string label in new[] { "ffmpeg:", "model (htdemucs", "tier (", "audio:", "library:", "socket:" })
            Assert.Contains(label, output);

        (exit, output, _) = await _rig.Run("doctor", "--json");
        Assert.Equal(0, exit);
        using var json = CliTestRig.Parse(output);
        var root = json.RootElement;
        Assert.Equal("cpu", root.GetProperty("tier").GetString()); // nothing measured in this process, and no saved measurement
        Assert.Contains("not been measured", root.GetProperty("tierSentence").GetString());
        foreach (string key in new[] { "tierSentence", "engine", "modelId", "model", "ffmpeg", "audio", "library", "socket" })
            Assert.True(root.TryGetProperty(key, out _), key);
        Assert.True(root.GetProperty("model").GetProperty("ok").GetBoolean());
        Assert.True(root.GetProperty("audio").GetProperty("summary").GetString()!.Length > 0);
    }

    [Fact]
    public async Task Models_list_says_what_is_installed()
    {
        var (exit, output, _) = await _rig.Run("models", "list");
        Assert.Equal(0, exit);
        Assert.Contains("htdemucs (default): not installed", output); // the first-run manifest builds it from Meta's checkpoint, after consent
    }

    [Fact]
    public async Task Export_writes_the_stems_of_a_track_and_reports_progress_on_stderr()
    {
        string id = _rig.MakeTrack("my song", samples: 44_100);
        var (exit, output, error) = await _rig.Run("export", id, "-o", "stems", "--stem", "bass", "--stem", "drums");
        Assert.Equal(0, exit);
        string folder = Path.Combine(_rig.Temp, "stems", "my song");
        Assert.True(File.Exists(Path.Combine(folder, "drums.wav")));
        Assert.True(File.Exists(Path.Combine(folder, "bass.wav")));
        Assert.False(File.Exists(Path.Combine(folder, "vocals.wav")));
        Assert.Contains("Saved:", output);
        Assert.Contains("Writing drums.wav", error);
        Assert.Equal(44 + 44_100 * 2 * 2, new FileInfo(Path.Combine(folder, "bass.wav")).Length);
    }

    [Fact]
    public async Task Export_mix_writes_one_file_named_after_what_was_left_out()
    {
        string id = _rig.MakeTrack("my song", samples: 44_100);
        var (exit, output, _) = await _rig.Run("export", id, "-o", "stems", "--mix", "--except", "vocals");
        Assert.Equal(0, exit);
        string file = Assert.Single(Directory.GetFiles(Path.Combine(_rig.Temp, "stems", "my song")));
        Assert.Equal("my song (no vocals).wav", Path.GetFileName(file));
        Assert.Contains("my song (no vocals).wav", output);
        Assert.Equal(44 + 44_100 * 2 * 2, new FileInfo(file).Length);

        string error;
        (exit, _, error) = await _rig.Run("export", id, "-o", "stems", "--mix", "--except", "kazoo");
        Assert.NotEqual(0, exit);
        Assert.Contains("no stem called \"kazoo\"", error);
    }

    [Fact]
    public async Task Bench_prints_a_short_table_and_writes_the_JSON_report()
    {
        string report = Path.Combine(_rig.Temp, "report.json");
        var (exit, output, _) = await _rig.Run("bench", "--seconds", "10", "--runs", "1", "-o", report);
        Assert.Equal(0, exit);
        Assert.Contains("htdemucs on fake", output); // the fake engine of the test host
        Assert.Contains("realtime factor", output);
        Assert.Contains("warm 10 s chunk", output);
        Assert.Contains($"Report written to {report}", output);
        using var json = JsonDocument.Parse(File.ReadAllText(report));
        Assert.Equal("htdemucs", json.RootElement.GetProperty("model").GetString());
    }

    [Slow] // real ffmpeg decodes a real file
    [Fact]
    public async Task Split_separates_a_file_and_writes_one_WAV_per_stem_like_stem_split()
    {
        const int frames = 3 * 44100;
        string wav = Path.Combine(_rig.Temp, "ramp.wav");
        File.WriteAllBytes(wav, RampWav(frames));

        var (exit, output, error) = await _rig.Run("split", wav, "-o", "out");
        Assert.True(exit == 0, error);
        string folder = Path.Combine(_rig.Temp, "out", "ramp");
        foreach (string stem in CliTestRig.Stems) Assert.True(File.Exists(Path.Combine(folder, stem + ".wav")), stem);
        Assert.Contains("Done! Stems saved to " + folder, output);
        Assert.Contains("Separating", error);

        // The fake model makes every stem a quarter of the mix: the four WAVs sum back to the file.
        var stems = CliTestRig.Stems.Select(s => File.ReadAllBytes(Path.Combine(folder, s + ".wav"))).ToList();
        for (int i = 0; i < frames; i += 1009)
        {
            int left = 0;
            foreach (var bytes in stems) left += BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(44 + i * 4));
            short expected = (short)((i * 7 % 20000) - 10000);
            Assert.InRange(left, expected - 8, expected + 8);
        }
    }

    private static byte[] RampWav(int frames)
    {
        var pcm = new byte[frames * 4];
        for (int i = 0; i < frames; i++)
        {
            short left = (short)((i * 7 % 20000) - 10000);
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 4), left);
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 4 + 2), (short)-left);
        }
        var file = new byte[44 + pcm.Length];
        "RIFF"u8.CopyTo(file);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4), 36 + pcm.Length);
        "WAVEfmt "u8.CopyTo(file.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(22), 2);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(24), 44100);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(28), 44100 * 4);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(32), 4);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(34), 16);
        "data"u8.CopyTo(file.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(40), pcm.Length);
        pcm.CopyTo(file.AsSpan(44));
        return file;
    }
}

/// <summary>One CLI process serving as the host while others send it commands, over a real socket in a temp folder.</summary>
[Collection("control-socket")]
public class CliHostTests : IDisposable
{
    private readonly CliTestRig _rig = new();

    public void Dispose() => _rig.Dispose();

    [Fact]
    public async Task A_host_in_one_run_answers_status_from_another_and_stops_cleanly()
    {
        string id = _rig.MakeTrack("my song");
        var hostOut = new StringWriter();
        var hostErr = new StringWriter();
        using var stop = new CancellationTokenSource();
        var host = new CliApp(_rig.Options(TextWriter.Synchronized(hostOut), TextWriter.Synchronized(hostErr))).RunAsync(new[] { "host" }, stop.Token);
        await WaitFor(() => hostOut.ToString().Contains("is running"));
        // A Unix socket is a file; the Windows control channel is a named pipe, which has no path to look for.
        string socket = Path.Combine(_rig.Temp, "data", "ctl.sock");
        if (!OperatingSystem.IsWindows()) Assert.True(File.Exists(socket));

        var (exit, output, error) = await _rig.Run("status", "--json");
        Assert.True(exit == 0, error);
        using (var json = CliTestRig.Parse(output))
        {
            Assert.Equal("empty", json.RootElement.GetProperty("status").GetString());
            Assert.Equal("gpu", json.RootElement.GetProperty("tier").GetString());
        }

        (exit, output, _) = await _rig.Run("load", "--id", id);
        Assert.Equal(0, exit);
        Assert.Contains("Opened my song", output);
        (exit, output, _) = await _rig.Run("stem", "mute", "bass", "on");
        Assert.Equal(0, exit);
        Assert.Matches(@"bass\s+0\.0 dB\s+muted", output);

        (_, output, _) = await _rig.Run("status", "--json");
        using (var json = CliTestRig.Parse(output))
        {
            Assert.Equal("ready", json.RootElement.GetProperty("status").GetString());
            Assert.True(json.RootElement.GetProperty("stems").EnumerateArray().Single(s => s.GetProperty("name").GetString() == "bass").GetProperty("mute").GetBoolean());
        }

        // A batch command goes to the host that is running.
        (_, output, _) = await _rig.Run("doctor");
        Assert.Contains("This process is listening", output);

        // A second host refuses before it loads anything.
        (exit, _, error) = await _rig.Run("host");
        Assert.Equal(CliApp.Failed, exit);
        Assert.Contains("already running", error);

        stop.Cancel();
        Assert.Equal(0, await host.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Contains("host stopped", hostOut.ToString());
        Assert.False(File.Exists(socket));
        (exit, _, _) = await _rig.Run("status");
        Assert.Equal(CliApp.Failed, exit); // and now there is none
    }

    [Fact]
    public async Task Host_moves_the_songs_only_once_the_person_shared_them_and_a_single_command_never_does()
    {
        string id = _rig.MakeTrack("my song"); // in <temp>/library, which becomes the older usual folder of a made-up home
        string older = Path.Combine(_rig.Temp, "home", "Library", "Caches", "stem-splitter");
        Directory.CreateDirectory(Path.GetDirectoryName(older)!);
        Directory.Move(Path.Combine(_rig.Temp, "library"), older);
        string moved = Path.Combine(_rig.Temp, "home", "Music", "Shared Song Library", "songs", id);
        var options = _rig.Host with
        {
            LibraryRoot = null,
            DataRoot = null,
            Platform = Core.Platform.PlatformKind.MacOS,
            Environment = new StemSplitter.Platform.AppPathsEnvironment(Core.Platform.PlatformKind.MacOS, Path.Combine(_rig.Temp, "home"),
                n => n == BuildSettings.MoveLibraryVariable ? "1" : null, "501"),
        };
        CliOptions Cli(TextWriter output) => new(options, output, output, _rig.Temp);

        var list = new StringWriter();
        Assert.Equal(0, await new CliApp(Cli(list)).RunAsync(["library", "list"]));
        Assert.Contains("my song", list.ToString());
        Assert.True(Directory.Exists(Path.Combine(older, id)));

        await Host(async () => await Task.Delay(500)); // sharing is off: a host changes nothing
        Assert.True(Directory.Exists(Path.Combine(older, id)));
        Assert.False(Directory.Exists(Path.Combine(_rig.Temp, "home", "Music", "Shared Song Library")));

        Assert.Equal(0, await new CliApp(Cli(new StringWriter())).RunAsync(["library", "share", "--accept"]));
        Assert.True(Directory.Exists(Path.Combine(older, id))); // the command only says yes
        await Host(() => WaitFor(() => Directory.Exists(moved) && !Directory.Exists(Path.Combine(older, id))));

        async Task Host(Func<Task> whileRunning)
        {
            var hostOut = new StringWriter();
            using var stop = new CancellationTokenSource();
            var host = new CliApp(Cli(TextWriter.Synchronized(hostOut))).RunAsync(["host"], stop.Token);
            await WaitFor(() => hostOut.ToString().Contains("is running"));
            await whileRunning();
            stop.Cancel();
            Assert.Equal(0, await host.WaitAsync(TimeSpan.FromSeconds(30)));
        }

        list = new StringWriter();
        Assert.Equal(0, await new CliApp(Cli(list)).RunAsync(["library", "list"]));
        Assert.Contains("my song", list.ToString());
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        for (int i = 0; i < 400; i++)
        {
            if (condition()) return;
            await Task.Delay(25);
        }
        throw new TimeoutException("the host never reported it was running");
    }
}
