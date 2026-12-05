using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Tests;

public class FakeAudioEngineTests
{
    private const int Stems = 2;
    private const int Rate = 44100;

    private static (FakeAudioEngine Engine, ManualClock Clock) Open()
    {
        var clock = new ManualClock();
        var engine = new FakeAudioEngine(clock);
        engine.Open(new AudioEngineConfig(null, null, Stems, Rate));
        engine.Start();
        return (engine, clock);
    }

    /// <summary>n frames, each stem constant at (stem + 1) / 10 in both channels.</summary>
    private static float[] Frames(int n)
    {
        var data = new float[n * Stems * 2];
        for (int f = 0; f < n; f++)
            for (int s = 0; s < Stems; s++)
                data[f * 4 + s * 2] = data[f * 4 + s * 2 + 1] = (s + 1) / 10f;
        return data;
    }

    [Fact]
    public void A_record_tap_limit_keeps_only_the_newest_frames_when_nobody_reads_them()
    {
        var clock = new ManualClock();
        var engine = new FakeAudioEngine(clock) { RecordTapLimitFrames = 100 };
        engine.Open(new AudioEngineConfig(null, null, Stems, Rate));
        engine.Start();
        engine.Write(Frames(1000), 0);

        clock.Advance(TimeSpan.FromSeconds(1000.0 / Rate));

        Assert.Equal(1000, engine.Clock.FramesPlayed);
        Assert.Equal(100, engine.RecordTapFrames);
    }

    [Fact]
    public void Advancing_the_clock_plays_that_many_frames()
    {
        var (engine, clock) = Open();
        Assert.Equal(Rate, engine.Write(Frames(Rate), 0));

        clock.Advance(TimeSpan.FromSeconds(0.5));

        Assert.Equal(Rate / 2, engine.Clock.FramesPlayed);
        Assert.Equal(Rate / 2, engine.QueuedFrames);
        Assert.Equal(0, engine.Clock.Underruns);
    }

    [Fact]
    public void An_empty_queue_counts_underruns()
    {
        var (engine, clock) = Open();
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(0, engine.Clock.FramesPlayed);
        Assert.Equal(Rate, engine.Clock.Underruns);
    }

    [Fact]
    public void Audio_from_a_stale_generation_is_dropped_and_flush_clears_the_queue()
    {
        var (engine, clock) = Open();
        engine.Write(Frames(1000), 0);
        engine.Flush(1);

        Assert.Equal(0, engine.QueuedFrames);
        Assert.Equal(0, engine.Write(Frames(1000), 0)); // old generation
        Assert.Equal(1000, engine.Write(Frames(1000), 1));
        clock.Advance(TimeSpan.FromSeconds(0.01));
        Assert.Equal(1u, engine.Clock.Generation);
    }

    [Fact]
    public void Gains_apply_to_the_levels_and_the_record_tap()
    {
        var (engine, clock) = Open();
        engine.SetStemGain(0, 0f);      // mute stem 0 (0.1)
        engine.SetMasterGain(0.5f);     // stem 1 is 0.2 -> 0.1 at the master
        engine.Write(Frames(100), 0);
        clock.Advance(TimeSpan.FromSeconds(100.0 / Rate));

        var peaks = new float[Stems];
        engine.ReadLevels(peaks, out _, out var master);
        Assert.Equal(0f, peaks[0]);
        Assert.Equal(0.2f, peaks[1], 5);
        Assert.Equal(0.1f, master, 5);

        var tap = new float[200];
        Assert.Equal(100, engine.ReadRecordTap(tap));
        Assert.Equal(0.1f, tap[0], 5);
    }

    [Fact]
    public void Write_before_open_fails_clearly()
    {
        var engine = new FakeAudioEngine(new ManualClock());
        Assert.Throws<InvalidOperationException>(() => engine.Write(new float[4], 0));
    }
}
