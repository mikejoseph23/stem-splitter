using StemSplitter.Core.Platform;
using StemSplitter.Platform.Audio;

namespace StemSplitter.Platform.Tests.Audio;

/// <summary>
/// The shim across a reopen, offline: entering live mode, or turning monitoring on or off, closes and opens the engine
/// again (possibly with another stem count), and the player then re-applies the gains and the monitor. What it relies on
/// is that a reopen leaves nothing queued, nothing in the taps, and that the new settings take effect from the first frame.
/// </summary>
public class ReopenRenderTests
{
    private static int Ramp => StemAudioNative.sa_ramp_frames();

    [Fact]
    public async Task A_reopen_with_a_new_stem_count_starts_empty_and_mixes_the_re_applied_monitor()
    {
        await using var e = MixerRenderTests.Offline(1);
        int n = Ramp + 200;
        var input = new float[n * 2];
        for (int i = 0; i < n; i++) { input[2 * i] = 0.4f; input[2 * i + 1] = -0.4f; }

        // A file-mode run with the monitor on, queued audio left over and something in the taps.
        e.SetMonitor(true, 0.5f);
        e.SetMasterGain(0.5f);
        e.Write(MixerRenderTests.Frames(1, n * 2, (_, _, _) => 0.2f), 0);
        MixerRenderTests.Render(e, n, input);
        Assert.True(e.QueuedFrames > 0);

        // Live mode: four stems. The engine is opened again, as StemPlayer.EnsureEngineLocked does.
        e.OpenOffline(new AudioEngineConfig(null, "fake-in", 4));
        Assert.Equal(0, e.QueuedFrames);
        Assert.Equal(0, e.ReadRecordTap(new float[n * 2]));
        Assert.Equal(0, e.ReadInput(new float[n * 2]));

        // The player re-applies the fader and the monitor; the new stems and the input are heard from the first settled frame.
        for (int s = 0; s < 4; s++) e.SetStemGain(s, 1f);
        e.SetMasterGain(0.5f);
        e.SetMonitor(true, 0.5f);
        Assert.Equal(n, e.Write(MixerRenderTests.Frames(4, n, (_, s, c) => c == 0 ? 0.05f * (s + 1) : 0f), 0));
        var o = MixerRenderTests.Render(e, n, input);

        // Settled: stems 0.05 + 0.10 + 0.15 + 0.20 = 0.5 left; the input adds 0.4 * 0.5 = 0.2 left and -0.2 right; times 0.5.
        Assert.Equal((0.5f + 0.2f) * 0.5f, o[2 * (n - 1)], 5);
        Assert.Equal(-0.2f * 0.5f, o[2 * (n - 1) + 1], 5);
        var tap = new float[n * 2 + 20];
        Assert.Equal(n, e.ReadRecordTap(tap));
        Assert.Equal(o, tap.AsSpan(0, n * 2).ToArray());
    }

    [Fact]
    public async Task A_reopen_without_the_input_ends_monitoring_when_the_player_says_so()
    {
        await using var e = MixerRenderTests.Offline(4);
        int n = Ramp + 200;
        var input = new float[n * 2];
        for (int i = 0; i < n * 2; i++) input[i] = 0.4f;
        e.SetMonitor(true, 1f);
        e.Write(MixerRenderTests.Frames(4, n, (_, _, _) => 0f), 0);
        var heard = MixerRenderTests.Render(e, n, input);
        Assert.Equal(0.4f, heard[2 * (n - 1)], 5);

        // Monitoring off in live mode: reopened, and the player turns the monitor off on the open engine.
        e.OpenOffline(new AudioEngineConfig(null, null, 4));
        e.SetMonitor(false, 1f);
        e.Write(MixerRenderTests.Frames(4, n, (_, _, _) => 0f), 0);
        var silent = MixerRenderTests.Render(e, n, input);
        Assert.Equal(0f, silent[2 * (n - 1)]);
        Assert.Equal(0f, silent[2 * (n - 1) + 1]);
    }
}
