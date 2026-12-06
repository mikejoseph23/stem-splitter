using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Shapes;

namespace StemSplitter.Cli.Tests.Recording;

/// <summary>The capture verbs, and the plain-text output of the capture, monitor and record commands.</summary>
public class CaptureVerbTests : IDisposable
{
    private readonly CliTestRig _rig = new();

    public void Dispose() => _rig.Dispose();

    private static string Text(string command, object result)
    {
        var output = new StringWriter();
        Formatter.Write(command, CommandJson.ToElement(result), output);
        return output.ToString().ReplaceLineEndings("\n");
    }

    [Fact]
    public void Capture_start_takes_one_thing_to_capture_as_an_option()
    {
        var (verb, app) = _rig.Bind("capture", "start", "--app", "Some Player");
        Assert.Equal("capture.start", verb.Spec.Name);
        Assert.Equal("Some Player", app.GetProperty("app").GetString());
        Assert.False(app.TryGetProperty("system", out _));

        Assert.True(_rig.Bind("capture", "start", "--system").Args.GetProperty("system").GetBoolean());
        Assert.Equal("USB Interface", _rig.Bind("capture", "start", "--input", "USB Interface").Args.GetProperty("input").GetString());

        var (_, simulate) = _rig.Bind("capture", "start", "--simulate", "song.mp3", "--keep-stems");
        Assert.Equal(Path.Combine(_rig.Temp, "song.mp3"), simulate.GetProperty("simulate").GetString()); // relative to where it was typed
        Assert.True(simulate.GetProperty("keepStems").GetBoolean());
    }

    [Fact]
    public void The_pickers_kind_and_id_are_not_command_line_options()
    {
        var names = CommandCatalog.Get("capture.start").Args.GetProperties()
            .Where(p => p.GetCustomAttributes(typeof(CommandArgAttribute), false).Length > 0).Select(p => p.Name);
        Assert.Equal(new[] { "App", "System", "Input", "Simulate", "KeepStems" }, names);
    }

    [Fact]
    public async Task Without_a_running_host_the_capture_commands_say_how_to_start_one()
    {
        foreach (var line in new[] { new[] { "capture", "sources" }, new[] { "capture", "start", "--system" }, new[] { "capture", "stop" } })
        {
            var (exit, _, err) = await _rig.Run(line);
            Assert.NotEqual(0, exit);
            Assert.Contains("stem-splitter host", err);
        }
    }

    [Fact]
    public void Sources_are_listed_with_what_does_not_work_and_the_permissions_in_words()
    {
        var text = Text("capture.sources", new CaptureSourcesResult(
            [new CaptureSourceInfo("app", "com.example.tone", "Tone Player"), new CaptureSourceInfo("system", "system", "System"), new CaptureSourceInfo("input", "mic-1", "Test Microphone")],
            new CapabilityInfo(true), new CapabilityInfo(true), new CapabilityInfo(false, "Capturing from an input device is not built yet."),
            "granted", "notDetermined"));
        Assert.Equal(
            "  app     Tone Player  (com.example.tone)\n" +
            "  system  System\n" +
            "  input   Test Microphone  (mic-1)\n" +
            "Capturing an input device: Capturing from an input device is not built yet.\n" +
            "System audio permission: allowed\n" +
            "Microphone permission:   not asked yet (the app asks the first time you capture)\n", text);
    }

    [Fact]
    public void A_machine_that_cannot_capture_prints_the_reasons_and_the_tier_refusal()
    {
        var text = Text("capture.sources", new CaptureSourcesResult(
            [], new CapabilityInfo(false, "Not on Linux yet."), new CapabilityInfo(false, "Not on Linux yet."), new CapabilityInfo(false, "Not on Linux yet."),
            "unsupported", "unsupported", "This machine is too slow for live capture."));
        Assert.StartsWith("Live capture is not offered on this computer: This machine is too slow for live capture.\nNothing can be captured right now.\n", text);
        Assert.Contains("Capturing an app: Not on Linux yet.", text);
        Assert.Contains("System audio permission: not available here", text);
    }

    [Fact]
    public void Starting_and_stopping_say_what_happened()
    {
        Assert.Equal(
            "Capturing Tone Player. The separated stems play 9.3 s after the original, and the original sound is silenced.\n" +
            "The session is added to the library when you stop.\n" +
            "Mix it with `stem mute`, `stem gain` and `stem solo`; end it with `capture stop`.\n",
            Text("capture.start", new CaptureStartResult("Tone Player", "app", 9.3, true, true)));

        Assert.StartsWith("Simulating a capture of song. The separated stems play 9.3 s after the original.\n",
            Text("capture.start", new CaptureStartResult("song", "simulate", 9.3, false, false)));

        var kept = new TrackWire { Id = "live1-htdemucs", Title = "Tone Player 2026-12-01 10.00" };
        Assert.Equal(
            "Stopped capturing Tone Player after 1:05; 2 parts arrived late and played as silence.\n" +
            "Kept in the library as \"Tone Player 2026-12-01 10.00\" (live1-htdemucs).\n" +
            "Back to the track that was open (abc-htdemucs).\n",
            Text("capture.stop", new CaptureStopResult("Tone Player", 65, 2, kept, "abc-htdemucs")));
        Assert.Equal("Stopped capturing System after 0:03.\n", Text("capture.stop", new CaptureStopResult("System", 3, 0, null, null)));
    }

    [Fact]
    public void Monitor_and_record_print_sentences_not_json()
    {
        Assert.Equal(
            "Monitoring: on\n  input       USB Interface\n  level       -6.0 dB\n  microphone  allowed\n",
            Text("monitor.set", new MonitorSetResult("USB Interface", true, -6, "granted")));
        Assert.Equal(
            "Monitoring: off\n  input       (system default)\n  level       0.0 dB\n  microphone  denied (turn it on in the system's privacy settings)\n",
            Text("monitor.set", new MonitorSetResult(null, false, 0, "denied")));

        Assert.Equal("Recording to /tmp/rec/take.wav\n", Text("record.start", new RecordResult("/tmp/rec/take.wav")));
        Assert.Equal(
            "Saved /tmp/rec/take.wav (0:12)\nMP3 copy: /tmp/rec/take.mp3\nThe stems were shifted by 23.5 ms to line up with what you played.\nNote: The MP3 copy was skipped.\n",
            Text("record.stop", new RecordResult("/tmp/rec/take.wav", 12, "/tmp/rec/take.mp3", true, 23.5, ["The MP3 copy was skipped."])));
    }
}
