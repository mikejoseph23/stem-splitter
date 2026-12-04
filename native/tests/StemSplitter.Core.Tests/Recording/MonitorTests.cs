#pragma warning disable xUnit1051
using System.Text.Json.Nodes;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;

namespace StemSplitter.Core.Tests.Recording;

/// <summary>Answers permission questions from a script and counts the asks.</summary>
internal sealed class ScriptedPermissions : IPermissions
{
    public ScriptedPermissions(PermissionState state, PermissionState? afterRequest = null, bool supported = true)
    {
        State = state;
        AfterRequest = afterRequest ?? state;
        Supported = supported;
    }

    public PermissionState State { get; private set; }
    public PermissionState AfterRequest { get; }
    public bool Supported { get; }
    public int Requests { get; private set; }

    public Capability Supports(PermissionKind kind) => Supported ? Capability.Yes : Capability.No("This OS has no microphone prompt.");
    public Task<PermissionState> CheckAsync(PermissionKind kind) => Task.FromResult(State);

    public Task<PermissionState> RequestAsync(PermissionKind kind)
    {
        Requests++;
        State = AfterRequest;
        return Task.FromResult(State);
    }
}

public class MonitorTests
{
    private const int Sr = PlayerRig.SampleRate;

    private static InputMonitor Monitor(PlayerRig rig, IPermissions? permissions = null) =>
        new(rig.Player, permissions ?? new ScriptedPermissions(PermissionState.Granted));

    private static float[] Input(int start, int count, float scale = 1)
    {
        var data = new float[count * 2];
        for (int f = 0; f < count; f++)
            for (int c = 0; c < 2; c++) data[f * 2 + c] = RecorderRig.InputValue(start + f, c) * scale;
        return data;
    }

    // ----------------------------------------------------------------------------------------- state

    [Fact]
    public void Monitoring_starts_off_with_no_device_and_unity_gain_and_opens_no_input()
    {
        using var rig = new PlayerRig();
        Assert.Equal(PlayerMonitor.Off, rig.Now.Monitor);
        Assert.Null(rig.Audio.OpenConfig);
    }

    [Fact]
    public async Task Turning_it_on_with_no_track_opens_the_input_and_you_hear_yourself()
    {
        using var rig = new PlayerRig();
        var monitor = Monitor(rig);

        var state = await monitor.SetAsync(new MonitorChange(On: true, GainDb: -6.0206));

        Assert.True(state.On);
        Assert.Equal("Fake Input", state.Device);                      // the system default input
        Assert.Equal(-6.0206, state.GainDb, 4);
        Assert.Equal("fake-in", rig.Audio.OpenConfig!.InputDeviceId);
        Assert.Equal(1, rig.Audio.OpenConfig!.StemCount);              // nothing loaded: one silent stem
        Assert.True(rig.Audio.IsStarted);
        Assert.Equal(state, rig.Now.Monitor);

        rig.Audio.PushInput(Input(0, 1000));
        rig.Tick(1000);
        var tap = rig.ReadTap();
        Assert.Equal(1000, tap.Length / 2);
        for (int i = 0; i < tap.Length; i++)
            Assert.Equal(Input(0, 1000)[i] * 0.5f, tap[i], 3);
        rig.Audio.ReadLevels(new float[1], out float monitorPeak, out _);
        Assert.True(monitorPeak > 0);
    }

    [Fact]
    public async Task The_device_and_the_gain_are_remembered_and_monitoring_itself_is_always_off_at_launch()
    {
        string settings;
        using (var rig = new PlayerRig())
        {
            var state = await Monitor(rig).SetAsync(new MonitorChange(Device: "Fake Input", On: true, GainDb: -12));
            Assert.True(state.On);
            rig.Settings.Flush();
            settings = File.ReadAllText(rig.Paths.SettingsFile);
        }
        var json = JsonNode.Parse(settings)!;
        Assert.Equal("fake-in", (string?)json["inputDevice"]);                 // the id: it survives a rename
        Assert.Equal(-12, (double)json["monitor"]!["gainDb"]!, 6);

        using var again = new PlayerRig(settingsJson: settings);
        Assert.Equal(new PlayerMonitor("Fake Input", false, -12), again.Now.Monitor);
        Assert.Null(again.Audio.OpenConfig);
    }

    [Fact]
    public async Task A_device_is_found_by_name_or_id_and_default_clears_the_choice()
    {
        using var rig = new PlayerRig();
        var monitor = Monitor(rig);
        Assert.Equal("Fake Input", (await monitor.SetAsync(new MonitorChange(Device: "fake input"))).Device);
        Assert.Equal("fake-in", rig.Settings.InputDevice);
        Assert.Equal("Fake Input", (await monitor.SetAsync(new MonitorChange(Device: "fake-in"))).Device);

        Assert.Null((await monitor.SetAsync(new MonitorChange(Device: "default"))).Device);
        Assert.Null(rig.Settings.InputDevice);

        var refused = await Assert.ThrowsAsync<PlayerRefusedException>(() => monitor.SetAsync(new MonitorChange(Device: "Studio 2")));
        Assert.Contains("no input device called \"Studio 2\"", refused.Message);
        Assert.False(rig.Now.Monitor.On);
    }

    [Fact]
    public async Task The_fader_is_clamped_and_changing_it_does_not_reopen_the_audio()
    {
        using var rig = new PlayerRig();
        var monitor = Monitor(rig);
        await monitor.SetAsync(new MonitorChange(On: true));
        var opened = rig.Audio.OpenConfig;

        Assert.Equal(6, (await monitor.SetAsync(new MonitorChange(GainDb: 40))).GainDb);
        Assert.Equal(-60, (await monitor.SetAsync(new MonitorChange(GainDb: -500))).GainDb);
        Assert.Same(opened, rig.Audio.OpenConfig);
        Assert.True(rig.Now.Monitor.On);

        rig.Audio.PushInput(Input(0, 100));
        rig.Tick(100);
        Assert.All(rig.ReadTap(), v => Assert.Equal(0f, v));     // -60 dB is silence
    }

    // ------------------------------------------------------------------------------------ with a track

    [Fact]
    public async Task Turning_it_on_while_a_track_plays_keeps_playing_from_the_same_place_with_the_input_mixed_in()
    {
        using var rig = new PlayerRig(chunkSamples: 1000);
        var (_, seed) = await rig.LoadAsync(5, 4000);
        rig.Jobs.WaitIdle();
        rig.Player.Play();
        rig.Tick(500);
        Assert.Null(rig.Audio.OpenConfig!.InputDeviceId);

        await Monitor(rig).SetAsync(new MonitorChange(On: true, GainDb: -6.0206));

        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);
        Assert.Equal(500, rig.Now.PositionSamples);
        Assert.Equal("fake-in", rig.Audio.OpenConfig!.InputDeviceId);
        Assert.Equal(rig.Now.Track!.Sources.Count + 1, rig.Audio.OpenConfig!.StemCount); // the stems and the count-in's click channel

        rig.Audio.PushInput(Input(0, 400));
        rig.Tick(400);
        Assert.Equal(900, rig.Now.PositionSamples);
        var tap = rig.ReadTap();
        var expected = PlayerRig.Expected(seed, 500, 400);
        var heard = Input(0, 400);
        for (int i = 0; i < expected.Length; i++) expected[i] += heard[i] * 0.5f;
        PlayerRig.AssertAudio(expected, tap, "stems and the monitor input");
    }

    [Fact]
    public async Task Turning_it_off_closes_the_input_again_and_playback_goes_on()
    {
        using var rig = new PlayerRig(chunkSamples: 1000);
        await rig.LoadAsync(5, 4000);
        rig.Jobs.WaitIdle();
        var monitor = Monitor(rig);
        await monitor.SetAsync(new MonitorChange(On: true));
        rig.Player.Play();
        rig.Tick(300);

        await monitor.SetAsync(new MonitorChange(On: false));

        Assert.Null(rig.Audio.OpenConfig!.InputDeviceId);          // the microphone is released
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);
        Assert.Equal(300, rig.Now.PositionSamples);
        rig.Tick(200);
        Assert.Equal(500, rig.Now.PositionSamples);
    }

    [Fact]
    public async Task Turning_it_off_with_nothing_playing_closes_the_device()
    {
        using var rig = new PlayerRig();
        var monitor = Monitor(rig);
        await monitor.SetAsync(new MonitorChange(On: true));
        Assert.Equal(AudioEngineStatus.Running, rig.Audio.Status);

        await monitor.SetAsync(new MonitorChange(On: false));

        Assert.Equal(AudioEngineStatus.Closed, rig.Audio.Status);
        Assert.False(rig.Now.Monitor.On);
    }

    [Fact]
    public async Task Pausing_keeps_the_device_running_while_monitoring_so_you_still_hear_yourself()
    {
        using var rig = new PlayerRig(chunkSamples: 1000);
        await rig.LoadAsync(5, 4000);
        rig.Jobs.WaitIdle();
        await Monitor(rig).SetAsync(new MonitorChange(On: true));
        rig.Player.Play();
        rig.Tick(300);

        rig.Player.Pause();

        Assert.Equal(PlayerStatus.Paused, rig.Now.Status);
        Assert.Equal(AudioEngineStatus.Running, rig.Audio.Status);
        rig.ReadTap();
        rig.Audio.PushInput(Input(0, 100));
        rig.Idle(100);
        Assert.Equal(100, rig.ReadTap().Length / 2);               // the monitor still reaches the output
        Assert.Equal(300, rig.Now.PositionSamples);                 // and the playhead did not move
    }

    [Fact]
    public async Task A_recording_that_began_with_monitoring_on_keeps_the_input_open_until_it_is_released()
    {
        using var rig = new PlayerRig();
        var monitor = Monitor(rig);
        await monitor.SetAsync(new MonitorChange(On: true));
        rig.Player.HoldInput(true);

        await monitor.SetAsync(new MonitorChange(On: false));
        Assert.Equal("fake-in", rig.Audio.OpenConfig!.InputDeviceId);       // not cut in the middle of a take
        Assert.False(rig.Now.Monitor.On);

        rig.Player.HoldInput(false);
        Assert.Equal(AudioEngineStatus.Closed, rig.Audio.Status);
    }

    [Fact]
    public async Task Monitoring_cannot_be_started_in_the_middle_of_a_recording_because_the_audio_would_have_to_reopen()
    {
        using var rig = new PlayerRig(chunkSamples: 1000);
        await rig.LoadAsync(5, 4000);
        rig.Jobs.WaitIdle();
        rig.Player.Play();
        rig.Tick(100);
        rig.Player.SetRecording(new PlayerRecording(true, "x.wav", 1));

        var refused = await Assert.ThrowsAsync<PlayerRefusedException>(() => Monitor(rig).SetAsync(new MonitorChange(On: true)));

        Assert.Contains("Stop the recording", refused.Message);
        Assert.False(rig.Now.Monitor.On);
        Assert.Null(rig.Audio.OpenConfig!.InputDeviceId);
        Assert.Equal(PlayerStatus.Playing, rig.Now.Status);
    }

    // ---------------------------------------------------------------------------------- permission

    [Fact]
    public async Task A_denied_microphone_stops_before_the_device_opens_and_says_where_to_turn_it_on()
    {
        using var rig = new PlayerRig();
        var permissions = new ScriptedPermissions(PermissionState.Denied);
        var monitor = Monitor(rig, permissions);

        var refused = await Assert.ThrowsAsync<PlayerRefusedException>(() => monitor.SetAsync(new MonitorChange(On: true)));

        Assert.Equal(InputMonitor.DeniedSentence, refused.Message);
        Assert.Contains(PlatformWording.Current == PlatformKind.Windows ? "Privacy & security, Microphone" : "Privacy & Security, Microphone", refused.Message);
        Assert.Null(rig.Audio.OpenConfig);                    // nothing was opened
        Assert.False(rig.Now.Monitor.On);
        Assert.Equal(0, permissions.Requests);                // denied is not asked again
        Assert.Equal("denied", await monitor.MicrophoneStateAsync());
    }

    [Fact]
    public async Task A_microphone_never_asked_for_is_asked_for_when_monitoring_is_turned_on()
    {
        using var rig = new PlayerRig();
        var permissions = new ScriptedPermissions(PermissionState.NotDetermined, afterRequest: PermissionState.Granted);
        var state = await Monitor(rig, permissions).SetAsync(new MonitorChange(On: true));
        Assert.True(state.On);
        Assert.Equal(1, permissions.Requests);

        using var rig2 = new PlayerRig();
        var no = new ScriptedPermissions(PermissionState.NotDetermined, afterRequest: PermissionState.Denied);
        var refused = await Assert.ThrowsAsync<PlayerRefusedException>(() => Monitor(rig2, no).SetAsync(new MonitorChange(On: true)));
        Assert.Equal(InputMonitor.DeniedSentence, refused.Message);
        Assert.Null(rig2.Audio.OpenConfig);
    }

    [Fact]
    public async Task The_permission_is_not_asked_for_a_change_that_opens_nothing()
    {
        using var rig = new PlayerRig();
        var permissions = new ScriptedPermissions(PermissionState.Denied);
        var monitor = Monitor(rig, permissions);

        var state = await monitor.SetAsync(new MonitorChange(GainDb: -3, Device: "Fake Input"));   // monitoring is off

        Assert.False(state.On);
        Assert.Equal(-3, state.GainDb);
        Assert.Null(rig.Audio.OpenConfig);
        await monitor.SetAsync(new MonitorChange(On: false));                                      // turning it off needs no permission either
    }

    [Fact]
    public async Task Where_the_os_has_no_microphone_prompt_the_device_just_opens()
    {
        using var rig = new PlayerRig();
        var monitor = Monitor(rig, new ScriptedPermissions(PermissionState.Unsupported, supported: false));
        Assert.True((await monitor.SetAsync(new MonitorChange(On: true))).On);
        Assert.Equal("unsupported", await monitor.MicrophoneStateAsync());
    }
}
