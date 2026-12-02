#pragma warning disable xUnit1051 // slow tests: a cancelled test run is handled by the timeouts below
using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Live;
using StemSplitter.Core.Player;
using StemSplitter.Tests;

namespace StemSplitter.Cli.Tests.Integration;

/// <summary>
/// <c>capture start --simulate &lt;test track&gt;</c> through a host with the real engine, ffmpeg and library, driven by
/// the command line: the session reports the delay D that the host's own calibration gives, plays the separated stems
/// (levels show sound once D has passed), keeps file separation off the model, and stops cleanly: the track that was open
/// comes back and the session is a track in the library. The audio device is a fake that keeps real time.
/// </summary>
[Slow]
[Collection("m12-native")]
public class CaptureSimulateSlowTests(IntegrationEnvironment env, ITestOutputHelper output)
{
    [Fact]
    public async Task Simulating_a_capture_of_a_test_track_reports_D_plays_after_D_and_stops_cleanly()
    {
        await using var host = await RunningHost.StartAsync(env, fakeAudioDevice: true, cwd: env.NewFolder("cwd"));
        var cli = host.Cli;
        string engine = await IntegrationEnvironment.EngineOf(cli);
        var model = host.App.Host.Get<IWindowModel>();
        var expected = host.App.Host.Get<LiveSessionFactory>().DelayFor(model.Descriptor);
        Measurements.Record(output, $"capture --simulate on the {engine} engine: expected D {expected.Seconds:0.000} s (window {expected.WindowSeconds:0.000} s + 2 x {expected.WindowP99Seconds:0.000} s + {LiveDelay.MarginSeconds:0.0} s, basis {expected.Basis})");

        // A file is open first, so stopping has something to return to.
        var opened = (await cli.Json("load", Where.TestTrack(2))).GetProperty("track").Deserialize<TrackWire>(CommandJson.Options)!;

        var started = (await cli.Json("capture", "start", "--simulate", Where.TestTrack(1), "--keep-stems")).Deserialize<CaptureStartResult>(CommandJson.Options)!;
        Assert.Equal("simulate", started.Kind);
        Assert.Equal("1", started.Source);
        Assert.True(started.KeepingStems);
        Assert.Equal(expected.Seconds, started.DelaySeconds, 3); // D, as the session reports it

        var status = (await cli.Json("status")).Deserialize<PlayerSnapshotWire>(CommandJson.Options)!;
        Assert.Equal(PlayerMode.Live, status.Mode);
        Assert.Equal(expected.Seconds, status.Live!.DelaySeconds, 3);
        Assert.True(host.App.Jobs.IsPaused); // the model is the session's
        Assert.Equal(4, status.Stems.Count);

        // Nothing sounds for D seconds; then the separated stems play, with the mixer on them.
        await host.WaitFor(s => s.Position > 1.0, "a second of the delayed audio", seconds: expected.Seconds + 30);
        var levels = (await cli.Json("levels")).Deserialize<LevelsResult>(CommandJson.Options)!;
        Assert.True(levels.Master > 0.001f, $"the master level is {levels.Master}: nothing is playing");
        await cli.Json("stem", "mute", "vocals", "on");
        Assert.True(host.Now.Stems.Single(s => s.Name == "vocals").Mute);
        var live = host.Now.Live!;
        Assert.Equal(0, live.LateWindows);
        Assert.Equal(0, host.Player.Underruns);
        Measurements.Record(output, $"capture --simulate: playing {host.Now.Position:0.0} s into the session, {live.SecondsCaptured:0.0} s captured, {live.LateWindows} late windows");

        var stopped = (await cli.Json("capture", "stop")).Deserialize<CaptureStopResult>(CommandJson.Options)!;
        Assert.Equal(opened.Id, stopped.RestoredTrack);
        Assert.False(host.App.Jobs.IsPaused);
        Assert.Equal(PlayerMode.File, host.Now.Mode);
        Assert.Equal(opened.Id, host.Now.Track!.Id);
        Assert.Null(host.Now.Error);

        var kept = stopped.Kept!;
        Assert.Equal("capture", kept.Kind);
        Assert.True(kept.Complete);
        Assert.InRange(kept.Duration, stopped.SecondsCaptured - 0.1, stopped.SecondsCaptured + 0.1);
        Assert.InRange(stopped.SecondsCaptured, expected.Seconds + 1, expected.Seconds + 60);
        Assert.Contains(host.App.Library.List(), t => t.Id == kept.Id);
    }
}
