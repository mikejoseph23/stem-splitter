#pragma warning disable xUnit1051
using Microsoft.Extensions.DependencyInjection;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Core.Recording;

namespace StemSplitter.Hosting.Tests.Recording;

public class RecordCommandTests : IAsyncLifetime
{
    private CommandRig _rig = null!;

    public async ValueTask InitializeAsync() => _rig = await CommandRig.StartAsync();

    public async ValueTask DisposeAsync() => await _rig.DisposeAsync();

    private T Service<T>() where T : notnull => _rig.App.Host.Services.GetRequiredService<T>();

    [Fact]
    public void The_three_commands_are_remote_commands_in_the_catalog_with_handlers_in_the_host()
    {
        foreach (var name in new[] { "monitor.set", "record.start", "record.stop" })
        {
            Assert.Equal(CommandScope.Remote, CommandCatalog.Get(name).Scope);
            Assert.Contains(_rig.Bus.Catalog, s => s.Name == name);
        }
    }

    [Fact]
    public async Task Monitor_set_with_nothing_given_reports_the_state_and_the_microphone_permission()
    {
        var state = await _rig.Ok<MonitorSetResult>("monitor.set");
        Assert.False(state.On);
        Assert.Null(state.Device);
        Assert.Equal(0, state.GainDb);
        Assert.Equal("unsupported", state.Microphone);              // the test host has no permission prompt
        Assert.Null(Service<FakeAudioEngine>().OpenConfig);        // asking opens nothing
    }

    [Fact]
    public async Task Monitor_set_turns_it_on_with_the_device_and_level_the_ui_sends_and_off_again()
    {
        var on = await _rig.Ok<MonitorSetResult>("monitor.set", new { device = "Fake Input", on = true, gainDb = -9 });
        Assert.True(on.On);
        Assert.Equal("Fake Input", on.Device);
        Assert.Equal(-9, on.GainDb);
        Assert.Equal("fake-in", Service<FakeAudioEngine>().OpenConfig!.InputDeviceId);

        var snapshot = await _rig.Ok<PlayerSnapshotWire>("status");
        Assert.Equal(new PlayerMonitor("Fake Input", true, -9), snapshot.Monitor);

        var off = await _rig.Ok<MonitorSetResult>("monitor.set", new { on = false });
        Assert.False(off.On);
        Assert.Equal(-9, off.GainDb);                                // the level is kept
    }

    [Fact]
    public async Task Monitor_set_refuses_an_unknown_device_in_plain_words()
    {
        string sentence = await _rig.Fail("monitor.set", new { device = "Nope", on = true });
        Assert.Contains("There is no input device called \"Nope\"", sentence);
        Assert.False((await _rig.Ok<MonitorSetResult>("monitor.set")).On);
    }

    [Fact]
    public async Task Devices_list_shows_the_input_devices_monitor_set_takes()
    {
        var inputs = await _rig.Ok<DevicesResult>("devices.list", new { kind = "input" });
        Assert.Equal(new[] { "Fake Input" }, inputs.Devices.Select(d => d.Name));
        Assert.True(inputs.Devices[0].IsDefault);
    }

    [Fact]
    public async Task Recording_a_playing_track_writes_a_wav_under_the_recordings_folder_and_stop_returns_its_path()
    {
        var track = _rig.MakeTrack("take one", samples: 20_000, chunk: 10_000);
        await _rig.Ok<LoadResult>("load", new { id = track.Id });
        var clock = Service<ManualClock>();
        var player = Service<StemPlayer>();

        var started = await _rig.Ok<RecordResult>("record.start");
        Assert.StartsWith(Path.Combine(_rig.Temp, "recordings") + Path.DirectorySeparatorChar, started.Path);
        Assert.EndsWith(" take one.wav", started.Path);
        var recording = (await _rig.Ok<PlayerSnapshotWire>("status")).Recording;
        Assert.True(recording.Active, $"right after record.start the status says {recording}");

        await _rig.Ok<TransportResult>("play");
        clock.Advance(TimeSpan.FromSeconds(0.25));
        player.Pump();
        var stopped = await _rig.Ok<RecordResult>("record.stop");

        Assert.Equal(started.Path, stopped.Path);
        Assert.Equal(0.25, stopped.Seconds, 2);
        Assert.False(stopped.Aligned);
        Assert.Null(stopped.Warnings);
        var bytes = File.ReadAllBytes(stopped.Path!);
        long frames = (bytes.Length - 44) / 6;
        Assert.InRange(frames, 11_000, 11_050);                     // a quarter of a second at 44.1 kHz
        var after = (await _rig.Ok<PlayerSnapshotWire>("status")).Recording;
        Assert.False(after.Active);
        Assert.Equal(stopped.Path, after.Path);
    }

    [Fact]
    public async Task Stopping_with_nothing_recording_and_starting_twice_are_refused_in_plain_words()
    {
        Assert.Contains("Nothing is being recorded", await _rig.Fail("record.stop"));
        var started = await _rig.Ok<RecordResult>("record.start", new { label = "Once" });
        Assert.EndsWith(" Once.wav", started.Path);
        Assert.Contains("Already recording", await _rig.Fail("record.start"));
        await _rig.Ok<RecordResult>("record.stop");
    }

    [Fact]
    public async Task Stop_reports_a_reveal_that_cannot_be_done_as_a_warning_and_keeps_the_wav()
    {
        // The MP3 copy runs the real ffmpeg, which is the slow lane's business; the converter is tested with a fake runner.
        await _rig.Ok<RecordResult>("record.start");
        var stopped = await _rig.Ok<RecordResult>("record.stop", new { reveal = true });

        Assert.True(File.Exists(stopped.Path));
        Assert.Null(stopped.Mp3Path);
        Assert.NotNull(stopped.Warnings);
        Assert.Contains(stopped.Warnings!, w => w.Contains("switched off in tests"));
    }

    [Fact]
    public async Task A_recording_with_monitoring_on_is_shifted_by_the_latency_given()
    {
        await _rig.Ok<MonitorSetResult>("monitor.set", new { on = true });
        await _rig.Ok<RecordResult>("record.start", new { latencyMs = 10 });
        var stopped = await _rig.Ok<RecordResult>("record.stop");
        Assert.True(stopped.Aligned);
        Assert.Equal(10.0, stopped.ShiftMs, 1);
        Assert.Equal(441, (File.ReadAllBytes(stopped.Path!).Length - 44) / 6);   // nothing played, so the file is the shift alone
    }
}
