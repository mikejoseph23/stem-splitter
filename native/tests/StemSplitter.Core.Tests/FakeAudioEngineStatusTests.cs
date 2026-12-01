using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Tests;

/// <summary>The status, event, close and tap-reset members every <see cref="IAudioEngine"/> now has.</summary>
public class FakeAudioEngineStatusTests
{
    private static readonly AudioEngineConfig Config = new(null, null, 2);

    [Fact]
    public void Status_follows_open_start_stop_and_close_and_each_change_is_announced_once()
    {
        var engine = new FakeAudioEngine(new ManualClock());
        var seen = new List<AudioEngineStatus>();
        engine.StatusChanged += seen.Add;

        Assert.Equal(AudioEngineStatus.Closed, engine.Status);
        engine.Open(Config);
        engine.Open(Config); // already stopped: no change, no event
        engine.Start();
        engine.Start();
        engine.Stop();
        engine.Close();
        engine.Close();

        Assert.Equal(new[] { AudioEngineStatus.Stopped, AudioEngineStatus.Running, AudioEngineStatus.Stopped, AudioEngineStatus.Closed }, seen);
        Assert.Equal(AudioEngineStatus.Closed, engine.Status);
    }

    [Fact]
    public void A_lost_device_says_so_in_output_and_start_throws_the_same_sentence_until_the_next_open()
    {
        var engine = new FakeAudioEngine(new ManualClock());
        var seen = new List<AudioEngineStatus>();
        engine.StatusChanged += seen.Add;
        engine.Open(Config);
        engine.Start();
        Assert.True(engine.Output.Supported);

        engine.SimulateDeviceLost();
        Assert.Equal(AudioEngineStatus.Lost, engine.Status);
        Assert.False(engine.Output.Supported);
        Assert.Equal("The audio device was disconnected. Choose another output device.", engine.Output.Reason);
        Assert.Equal(AudioEngineStatus.Lost, seen[^1]);
        Assert.Equal(engine.Output.Reason, Assert.Throws<InvalidOperationException>(() => engine.Start()).Message);

        engine.Open(Config);
        Assert.True(engine.Output.Supported);
        Assert.Equal(AudioEngineStatus.Stopped, engine.Status);
        engine.Start();
    }

    [Fact]
    public void Close_drops_queued_audio_and_a_reopen_starts_clean()
    {
        var clock = new ManualClock();
        var engine = new FakeAudioEngine(clock);
        engine.Open(Config);
        engine.Write(new float[4 * 100], 0);
        Assert.Equal(100, engine.QueuedFrames);

        engine.Close();
        engine.Open(Config);
        Assert.Equal(0, engine.QueuedFrames);
    }

    [Fact]
    public void ResetTaps_drops_what_the_record_and_input_taps_hold()
    {
        var clock = new ManualClock();
        var engine = new FakeAudioEngine(clock);
        engine.Open(Config);
        engine.Start();
        engine.Write(new float[4 * 100], 0);
        clock.Advance(TimeSpan.FromSeconds(100.0 / 44100));
        engine.PushInput(new float[20]);

        engine.ResetTaps();
        Assert.Equal(0, engine.ReadRecordTap(new float[400]));
        Assert.Equal(0, engine.ReadInput(new float[400]));
    }

    [Fact]
    public void The_clock_reports_the_output_latency_it_was_given()
    {
        var engine = new FakeAudioEngine(new ManualClock()) { OutputLatencySeconds = 0.0173 };
        engine.Open(Config);
        Assert.Equal(0.0173, engine.Clock.OutputLatencySeconds);
    }

    [Fact]
    public void The_unsupported_engine_has_the_same_surface_and_never_pretends_to_be_open()
    {
        var engine = new UnsupportedAudioEngine("Audio playback is not available here.");
        var seen = new List<AudioEngineStatus>();
        engine.StatusChanged += seen.Add;
        engine.StatusChanged -= seen.Add;
        Assert.Equal(AudioEngineStatus.Closed, engine.Status);
        engine.Close();
        engine.ResetTaps();
        Assert.Empty(seen);
        Assert.Equal("Audio playback is not available here.", Assert.Throws<NotSupportedException>(() => engine.Open(Config)).Message);
    }
}
