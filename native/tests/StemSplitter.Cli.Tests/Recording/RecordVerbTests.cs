namespace StemSplitter.Cli.Tests.Recording;

public class RecordVerbTests : IDisposable
{
    private readonly CliTestRig _rig = new();

    public void Dispose() => _rig.Dispose();

    [Fact]
    public void Monitor_set_takes_on_or_off_first_and_the_device_and_level_as_options()
    {
        var (verb, args) = _rig.Bind("monitor", "set", "on", "--device", "USB Interface", "--gain-db", "-6");
        Assert.Equal("monitor.set", verb.Spec.Name);
        Assert.True(args.GetProperty("on").GetBoolean());
        Assert.Equal("USB Interface", args.GetProperty("device").GetString());
        Assert.Equal(-6, args.GetProperty("gainDb").GetDouble());

        var (_, off) = _rig.Bind("monitor", "set", "off");
        Assert.False(off.GetProperty("on").GetBoolean());
        Assert.False(off.TryGetProperty("device", out _));

        var (_, nothing) = _rig.Bind("monitor", "set");     // shows the state
        Assert.False(nothing.TryGetProperty("on", out _));

        var (_, short1) = _rig.Bind("monitor", "set", "-d", "default", "-g", "0");
        Assert.Equal("default", short1.GetProperty("device").GetString());
    }

    [Fact]
    public void Record_start_and_stop_take_the_label_the_latency_and_the_mp3_and_reveal_switches()
    {
        var (start, startArgs) = _rig.Bind("record", "start", "--label", "Jam", "--latency-ms", "23.5");
        Assert.Equal("record.start", start.Spec.Name);
        Assert.Equal("Jam", startArgs.GetProperty("label").GetString());
        Assert.Equal(23.5, startArgs.GetProperty("latencyMs").GetDouble());

        var (stop, stopArgs) = _rig.Bind("record", "stop", "--mp3", "--reveal");
        Assert.Equal("record.stop", stop.Spec.Name);
        Assert.True(stopArgs.GetProperty("mp3").GetBoolean());
        Assert.True(stopArgs.GetProperty("reveal").GetBoolean());

        var (_, plain) = _rig.Bind("record", "stop");
        Assert.False(plain.TryGetProperty("mp3", out _) && plain.GetProperty("mp3").GetBoolean());
    }

    [Fact]
    public async Task Without_a_running_host_the_commands_say_how_to_start_one()
    {
        foreach (var line in new[] { new[] { "monitor", "set", "on" }, new[] { "record", "start" }, new[] { "record", "stop" } })
        {
            var (exit, _, err) = await _rig.Run(line);
            Assert.NotEqual(0, exit);
            Assert.Contains("stem-splitter host", err);
        }
    }
}
