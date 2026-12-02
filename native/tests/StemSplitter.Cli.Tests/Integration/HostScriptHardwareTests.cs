#pragma warning disable xUnit1051 // hardware tests: a cancelled test run is handled by the timeouts below
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Hosting.Control;
using StemSplitter.Tests;

namespace StemSplitter.Cli.Tests.Integration;

/// <summary>
/// The host script of <see cref="HostScriptSlowTests"/> with the real audio engine on this Mac's default output.
/// <b>These play music through the speakers.</b> The master fader is set to -36 dB first, and every test checks the
/// level it reads back stays at -30 dBFS or lower. File playback opens no input device, so there is no permission prompt.
/// </summary>
[Hardware]
[Collection("m12-native")]
public class HostScriptHardwareTests(IntegrationEnvironment env, ITestOutputHelper output)
{
    private const double MasterDb = -36;
    private const double MaxPeak = 0.0316; // -30 dBFS, linear

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private static async Task Quiet(InProcessCli cli)
    {
        await cli.Json("mixer", "reset");
        await cli.Json("master", "gain", MasterDb.ToString(Invariant));
    }

    private static async Task AssertQuiet(InProcessCli cli, string when)
    {
        var levels = (await cli.Json("levels")).Deserialize<LevelsResult>(CommandJson.Options)!;
        Assert.True(levels.Master <= MaxPeak, $"{when}: the master peak is {levels.Master:0.0000}, above -30 dBFS ({MaxPeak}); stopping before it gets louder");
    }

    [Fact]
    public async Task Position_advances_in_real_time_for_60_seconds_with_no_underrun_then_a_far_seek_buffers_and_resumes()
    {
        string mix = await LongMix.PathAsync();
        await using var host = await RunningHost.StartAsync(env, fakeAudioDevice: false, cwd: env.NewFolder("cwd"));
        var cli = host.Cli;
        var audio = host.App.Host.Get<IAudioEngine>();
        Assert.True(audio.Output.Supported, "no usable audio output: " + audio.Output.Reason);
        string engine = await IntegrationEnvironment.EngineOf(cli);
        Assert.NotEqual("python", engine);
        Measurements.Record(output, $"hardware script on the {engine} engine, real audio engine ({audio.GetType().Name}), master {MasterDb} dB");

        try
        {
            await Quiet(cli);
            await using var watcher = (await RemoteCommandBus.TryConnectAsync(host.App.Control.Endpoint))!;
            var events = new List<PlayerStatus>();
            watcher.StateChanged += s => { lock (events) events.Add(s.Deserialize<PlayerSnapshotWire>(CommandJson.Options)!.Status); };
            await watcher.SubscribeAsync();

            var loaded = (await cli.Json("load", mix)).GetProperty("track").Deserialize<TrackWire>(CommandJson.Options)!;
            await host.WaitFor(s => s.Status == PlayerStatus.Ready, "the first chunk", seconds: 120);

            var sinceLoad = Stopwatch.StartNew();
            await cli.Json("play");
            await host.WaitFor(s => s.Status == PlayerStatus.Playing && s.Position > 0, "the first audio", seconds: 30);
            Measurements.Record(output, $"real engine: position moved {Measurements.Seconds(sinceLoad.Elapsed.TotalSeconds)} after play (output latency {audio.Clock.OutputLatencySeconds * 1000:0.0} ms)");
            await Task.Delay(2000); // let the device settle before the window opens
            await AssertQuiet(cli, "after the first seconds");

            // The window: the wall clock against the position the player reports, at both ends and every 5 s between.
            var wall = Stopwatch.StartNew();
            double position0 = host.Now.Position;
            double worst = 0;
            for (int second = 5; second <= 60; second += 5)
            {
                var wait = TimeSpan.FromSeconds(second) - wall.Elapsed;
                if (wait > TimeSpan.Zero) await Task.Delay(wait);
                double elapsed = wall.Elapsed.TotalSeconds;
                double advanced = host.Now.Position - position0;
                double drift = advanced - elapsed;
                worst = Math.Max(worst, Math.Abs(drift));
                Assert.Equal(PlayerStatus.Playing, host.Now.Status);
                if (second % 15 == 0) await AssertQuiet(cli, $"after {second} s");
                if (second == 60)
                {
                    Measurements.Record(output, $"real engine, 60 s window: the position advanced {advanced:0.0000} s in {elapsed:0.0000} s of wall time (drift {drift * 1000:+0.0;-0.0} ms, worst at any 5 s mark {worst * 1000:0.0} ms)");
                    Assert.True(Math.Abs(drift) <= 0.020, $"the position drifted {drift * 1000:0.0} ms from real time over {elapsed:0} s; the limit is 20 ms");
                }
            }
            Assert.Equal(0, host.Player.Underruns);
            Assert.Equal(0, audio.Clock.Underruns);

            // Far ahead, into audio that is not separated yet: it waits, then carries on by itself.
            var status = (await cli.Json("status")).Deserialize<PlayerSnapshotWire>(CommandJson.Options)!;
            double target = loaded.Duration - 30;
            int chunk = (int)(target * 44100 / status.Track!.ChunkSamples);
            Assert.False(status.ChunksReady[chunk], $"chunk {chunk} was already separated when the seek was sent; use a longer file");
            int before;
            lock (events) before = events.Count;
            var seek = Stopwatch.StartNew();
            await cli.Json("seek", target.ToString(Invariant));
            await host.WaitFor(s => s.Status == PlayerStatus.Playing && s.Position >= target, "playing again at the new place", seconds: 90);
            Measurements.Record(output, $"real engine: seek into chunk {chunk} of {status.ChunksReady.Count}, playing again after {Measurements.Seconds(seek.Elapsed.TotalSeconds)}");
            lock (events) Assert.Contains(PlayerStatus.Buffering, events.Skip(before));

            await Task.Delay(3000);
            await AssertQuiet(cli, "after the seek");
            Assert.Equal(PlayerStatus.Playing, host.Now.Status);
            await cli.Json("pause");
            Assert.Equal(PlayerStatus.Paused, host.Now.Status);
            Assert.Equal(0, host.Player.Underruns);
            Assert.Null(host.Now.Error);
        }
        finally
        {
            try { await cli.Json("pause"); } catch (Xunit.Sdk.XunitException) { /* already stopped */ }
            host.Player.Pause();
        }
    }

    [Fact]
    public async Task Seconds_from_load_to_first_audio_on_the_real_engine_for_each_test_track()
    {
        await using var host = await RunningHost.StartAsync(env, fakeAudioDevice: false, cwd: env.NewFolder("cwd"));
        var cli = host.Cli;
        Assert.True(host.App.Host.Get<IAudioEngine>().Output.Supported, "no usable audio output");
        await Quiet(cli);
        try
        {
            for (int number = 1; number <= 3; number++)
            {
                var clock = Stopwatch.StartNew();
                var track = (await cli.Json("load", Where.TestTrack(number))).GetProperty("track").Deserialize<TrackWire>(CommandJson.Options)!;
                await cli.Json("play");
                await host.WaitFor(s => s.Status == PlayerStatus.Playing && s.Position > 0, "the first audio", seconds: 60);
                Measurements.Record(output, $"{number}.m4a ({track.Duration:0.0} s), real audio engine: load to first audio {Measurements.Seconds(clock.Elapsed.TotalSeconds)}");
                await Task.Delay(1500);
                await AssertQuiet(cli, $"{number}.m4a");
                await cli.Json("pause");
            }
            Assert.Equal(0, host.Player.Underruns);
        }
        finally { host.Player.Pause(); }
    }

    [Fact]
    public async Task The_host_started_with_stem_splitter_host_is_driven_by_command_line_processes()
    {
        // The whole path a person uses: `stem-splitter host` in one terminal, `stem-splitter ...` in others. Underruns are
        // not visible from outside the process, so this checks the commands and the states; the test above counts them.
        string library = env.NewFolder("lib");
        var tier = new Dictionary<string, string> { ["STEM_TIER"] = "gpu" }; // a busy build machine must not turn the player into split-first
        await using var host = await HostProcess.StartAsync(library, env.DataRoot, tier, TimeSpan.FromSeconds(120));
        Measurements.Record(output, $"stem-splitter host (process) was ready {Measurements.Seconds(host.StartSeconds)} after it started");

        async Task<JsonElement> Run(params string[] args)
        {
            var result = await CliProcess.RunAsync(library, env.DataRoot, tier, TimeSpan.FromSeconds(120), args.Append("--json").ToArray());
            Assert.True(result.Exit == 0, $"stem-splitter {string.Join(' ', args)} exited {result.Exit}: {result.Err.Trim()} {result.Out.Trim()}");
            return JsonDocument.Parse(result.Out).RootElement.Clone();
        }

        try
        {
            await Run("master", "gain", MasterDb.ToString(Invariant));
            Assert.NotEqual("python", (await Run("doctor")).GetProperty("engine").GetString());
            var loaded = (await Run("load", Where.TestTrack(3))).GetProperty("track").Deserialize<TrackWire>(CommandJson.Options)!;
            var started = (await Run("play")).GetProperty("status").Deserialize<PlayerStatus>(CommandJson.Options);
            Assert.True(started is PlayerStatus.Playing or PlayerStatus.Buffering, $"play left the player {started}");
            await Task.Delay(4000);
            var playing = (await Run("status")).Deserialize<PlayerSnapshotWire>(CommandJson.Options)!;
            Assert.Equal(PlayerStatus.Playing, playing.Status);
            Assert.InRange(playing.Position, 2, 12);
            Assert.True((await Run("levels")).GetProperty("master").GetDouble() <= MaxPeak);

            double target = loaded.Duration / 2;
            await Run("seek", target.ToString(Invariant));
            await Task.Delay(4000);
            var later = (await Run("status")).Deserialize<PlayerSnapshotWire>(CommandJson.Options)!;
            Assert.Equal(PlayerStatus.Playing, later.Status);
            Assert.InRange(later.Position, target + 2, target + 12);

            Assert.Equal(PlayerStatus.Paused, (await Run("pause")).GetProperty("status").Deserialize<PlayerStatus>(CommandJson.Options));
            await Run("mixer", "reset");
        }
        finally
        {
            await CliProcess.RunAsync(library, env.DataRoot, tier, TimeSpan.FromSeconds(60), "pause");
        }
    }
}
