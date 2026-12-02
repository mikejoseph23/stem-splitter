#pragma warning disable xUnit1051 // slow tests: a cancelled test run is handled by the timeouts below
using System.Diagnostics;
using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Hosting.Control;
using StemSplitter.Tests;

namespace StemSplitter.Cli.Tests.Integration;

/// <summary>
/// A host with the real engine (native, Core ML), real ffmpeg and a real library, driven only through the command line.
/// The audio device is a fake that keeps real time (<see cref="RealTimeDevice"/>), so these tests make no sound and can
/// count underruns. The same script with the real device is in <see cref="HostScriptHardwareTests"/>.
/// </summary>
[Slow]
[Collection("m12-native")]
public class HostScriptSlowTests(IntegrationEnvironment env, ITestOutputHelper output)
{
    [Fact]
    public async Task Load_play_seek_far_ahead_buffer_resume_and_pause_with_no_underrun()
    {
        string mix = await LongMix.PathAsync();
        await using var host = await RunningHost.StartAsync(env, fakeAudioDevice: true, cwd: env.NewFolder("cwd"));
        var cli = host.Cli;
        string engine = await IntegrationEnvironment.EngineOf(cli);
        Assert.NotEqual("python", engine);
        Measurements.Record(output, $"host script on the {engine} engine, fake real-time audio device");

        // Everything the player announces, with the time it did.
        await using var watcher = (await RemoteCommandBus.TryConnectAsync(host.App.Control.Endpoint))!;
        var watch = Stopwatch.StartNew();
        var events = new List<(double At, PlayerStatus Status, double Position)>();
        watcher.StateChanged += s =>
        {
            var wire = s.Deserialize<PlayerSnapshotWire>(CommandJson.Options)!;
            lock (events) events.Add((watch.Elapsed.TotalSeconds, wire.Status, wire.Position));
        };
        await watcher.SubscribeAsync();

        await cli.Json("mixer", "reset");
        var loaded = (await cli.Json("load", mix)).GetProperty("track").Deserialize<TrackWire>(CommandJson.Options)!;
        double duration = loaded.Duration;
        Assert.InRange(duration, 3600, 4000);
        var loadTime = await host.WaitFor(s => s.Status == PlayerStatus.Ready, "the first chunk of the long file", seconds: 120);
        Measurements.Record(output, $"the long file ({duration:0} s): first chunk ready {Measurements.Seconds(loadTime)} after load returned");

        await cli.Json("play");
        double firstAudio = await host.WaitFor(s => s.Status == PlayerStatus.Playing && s.PositionSamples > 0, "the first audio", seconds: 60);
        Measurements.Record(output, $"the long file ({duration:0} s) started playing {Measurements.Seconds(firstAudio)} after play");

        // Twenty seconds of it, in real time, with nothing stalling.
        var twenty = Stopwatch.StartNew();
        double startPosition = host.Now.Position;
        while (twenty.Elapsed.TotalSeconds < 20)
        {
            await Task.Delay(250);
            Assert.Equal(PlayerStatus.Playing, host.Now.Status);
        }
        double played = host.Now.Position - startPosition;
        Assert.InRange(played, twenty.Elapsed.TotalSeconds - 0.3, twenty.Elapsed.TotalSeconds + 0.3);
        Assert.Equal(0, host.Player.Underruns);

        // Seek to audio the worker has not reached: the player waits for it, then plays by itself.
        var status = (await cli.Json("status")).Deserialize<PlayerSnapshotWire>(CommandJson.Options)!;
        double target = duration - 30;
        int chunk = (int)(target * 44100 / status.Track!.ChunkSamples);
        Assert.False(status.ChunksReady[chunk],
            $"chunk {chunk} was already separated when the seek was sent, so there is nothing to wait for; use a longer file ({status.ChunksReady.Count(r => r)} of {status.ChunksReady.Count} chunks were ready)");

        int before;
        lock (events) before = events.Count;
        var seek = Stopwatch.StartNew();
        await cli.Json("seek", target.ToString(System.Globalization.CultureInfo.InvariantCulture));
        await host.WaitFor(s => s.Status == PlayerStatus.Playing && s.Position >= target, "playing again at the new place", seconds: 90);
        Measurements.Record(output, $"seek into an unseparated chunk ({chunk} of {status.ChunksReady.Count}): playing again after {Measurements.Seconds(seek.Elapsed.TotalSeconds)}");
        lock (events)
        {
            var after = events.Skip(before).Select(e => e.Status).ToList();
            Assert.Contains(PlayerStatus.Buffering, after);
            Assert.True(after.IndexOf(PlayerStatus.Buffering) < after.LastIndexOf(PlayerStatus.Playing), "it should have buffered before it played again");
        }
        Assert.InRange(host.Now.Position, target, target + 5);

        await Task.Delay(3000);
        Assert.Equal(PlayerStatus.Playing, host.Now.Status);
        Assert.InRange(host.Now.Position, target + 2.5, target + 4);

        await cli.Json("pause");
        Assert.Equal(PlayerStatus.Paused, host.Now.Status);
        double paused = host.Now.Position;
        await Task.Delay(500);
        Assert.Equal(paused, host.Now.Position);

        Assert.Equal(0, host.Player.Underruns);
        Assert.Equal(0, host.App.Host.Get<FakeAudioEngine>().Clock.Underruns);
        Assert.Null(host.Now.Error);
    }

    [Fact]
    public async Task Seconds_from_load_to_first_audio_and_to_a_whole_separated_track_for_each_test_track()
    {
        await using var host = await RunningHost.StartAsync(env, fakeAudioDevice: true, cwd: env.NewFolder("cwd"));
        var cli = host.Cli;
        string engine = await IntegrationEnvironment.EngineOf(cli);
        Assert.NotEqual("python", engine);

        for (int number = 1; number <= 3; number++)
        {
            string file = Where.TestTrack(number);
            for (int repetition = 1; repetition <= 2; repetition++)
            {
                var clock = Stopwatch.StartNew();
                var track = (await cli.Json("load", file)).GetProperty("track").Deserialize<TrackWire>(CommandJson.Options)!;
                double loadReturned = clock.Elapsed.TotalSeconds;
                await cli.Json("play");
                await host.WaitFor(s => s.Status == PlayerStatus.Playing && s.PositionSamples > 0, "the first audio", seconds: 120);
                double firstAudio = clock.Elapsed.TotalSeconds;
                while (!host.App.Library.Info(track.Id).Complete)
                {
                    Assert.True(clock.Elapsed.TotalSeconds < 300, "the track did not finish separating in 5 minutes");
                    await Task.Delay(20);
                }
                double separated = clock.Elapsed.TotalSeconds;
                await cli.Json("pause");

                Measurements.Record(output,
                    $"{number}.m4a ({track.Duration:0.0} s) on {engine}, run {repetition}: load returned {Measurements.Seconds(loadReturned)}, " +
                    $"first audio {Measurements.Seconds(firstAudio)}, whole track separated {Measurements.Seconds(separated)} " +
                    $"({track.Duration / separated:0.0}x realtime, decode included, playing meanwhile)");

                Assert.True(firstAudio < 10, $"first audio took {firstAudio:0.0} s; the GPU tier promises a warm 10 s chunk in 3 s");
                Assert.True(track.Duration / separated >= 3, $"separated at {track.Duration / separated:0.0}x realtime; the GPU tier needs at least 3x");
                await cli.Json("library", "delete", track.Id); // the second run starts cold again, from a track that is not in the library
            }
        }
    }
}
