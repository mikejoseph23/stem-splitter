#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Core.Tests.Recording;

namespace StemSplitter.Core.Tests.Live;

/// <summary>
/// Input monitoring across a switch into and out of live mode, on the fake audio engine and the manual clock. Turning
/// monitoring on or off reopens the engine (the input device is opened only while it is on), and so does entering live
/// mode with a different stem count; none of that may lose or repeat a stem sample, change the live delay, or move the
/// input off its straight path. Output frame <c>k</c> of a live run is session sample <c>k - D</c>, and the monitored
/// input sounds at output frame <c>k</c> with no delay at all.
/// </summary>
public class MonitorAcrossLiveTests
{
    private const int Rate = LiveRig.Rate;
    private const double MonitorDb = -6.0206;           // a gain of 0.5
    private const float MonitorGain = 0.5f;
    private const float Tolerance = 2e-6f;

    private static float[] Input(long start, int count)
    {
        var data = new float[count * 2];
        for (int f = 0; f < count; f++)
            for (int c = 0; c < 2; c++) data[f * 2 + c] = RecorderRig.InputValue(start + f, c);
        return data;
    }

    private static InputMonitor MonitorFor(LiveRig rig) => new(rig.Player, new ScriptedPermissions(PermissionState.Granted));

    /// <summary>
    /// Drives <paramref name="rig"/> for <paramref name="seconds"/>, feeding the input device the same deterministic signal
    /// every step, whatever the monitor state, as a real device that is open keeps producing.
    /// </summary>
    private sealed class Run(LiveRig rig)
    {
        public long Frames { get; private set; }

        public void For(double seconds)
        {
            int steps = (int)Math.Round(seconds * 100);
            for (int i = 0; i < steps; i++)
            {
                rig.Audio.PushInput(Input(Frames, Rate / 100));
                rig.Step();
                Frames += Rate / 100;
            }
        }
    }

    /// <summary>
    /// The expected tap for output frames <c>[0, frames)</c> of a live run: the stems of session sample <c>k - D</c>, plus
    /// the input times the monitor gain on the frames where <paramref name="monitorOn"/> says the monitor was on. When the
    /// engine was reopened at output frame <paramref name="reopenAt"/>, the restarted device first plays
    /// <paramref name="primeFrames"/> frames of silent stems, then the run rejoins the live edge as it is then:
    /// <paramref name="rejoinSample"/> is the session sample it resumed with.
    /// </summary>
    private static float[] ExpectedTap(LiveRig rig, long frames, Func<long, bool> monitorOn, long reopenAt = -1, long rejoinSample = 0, long primeFrames = 0)
    {
        float[] expected;
        if (reopenAt < 0) expected = rig.Expected(-rig.D, (int)frames);
        else
        {
            var before = rig.Expected(-rig.D, (int)reopenAt);
            var silent = new float[primeFrames * 2];
            var after = rig.Expected(rejoinSample, (int)(frames - reopenAt - primeFrames));
            expected = before.Concat(silent).Concat(after).ToArray();
        }
        for (long k = 0; k < frames; k++)
        {
            if (!monitorOn(k)) continue;
            for (int c = 0; c < 2; c++) expected[k * 2 + c] += RecorderRig.InputValue(k, c) * MonitorGain;
        }
        return expected;
    }

    /// <summary>
    /// A reopen restarts at the live edge, which is the captured count less D. The captured count trails the clock by what
    /// the resampler still holds (210 frames, 4.8 ms, even at 44.1 kHz), so the output repeats that much; it must never be
    /// more than one capture block (10 ms).
    /// </summary>
    private static void AssertSmallRejoin(long rejoinSample, long reopenAt, long d)
    {
        long jump = rejoinSample - (reopenAt - d);
        Assert.InRange(jump, -Rate / 100, Rate / 100);
    }

    private static void AssertTap(float[] expected, float[] actual, string what)
    {
        Assert.True(expected.Length == actual.Length, $"{what}: expected {expected.Length / 2} frames, the engine played {actual.Length / 2}");
        for (int i = 0; i < expected.Length; i++)
            Assert.True(Math.Abs(expected[i] - actual[i]) <= Tolerance, $"{what}: frame {i / 2} channel {i % 2}: expected {expected[i]}, got {actual[i]}");
    }

    /// <summary>Energy of the stems alone, to show a check is not vacuous.</summary>
    private static double Energy(float[] mix, long from, long to)
    {
        double sum = 0;
        for (long i = from * 2; i < to * 2; i++) sum += (double)mix[i] * mix[i];
        return sum;
    }

    [Fact]
    public async Task Monitoring_turned_on_before_the_capture_carries_into_live_mode_and_the_input_is_heard_at_once()
    {
        using var rig = new LiveRig(LiveSessionTests.Music(4, seed: 3));
        var monitor = MonitorFor(rig);

        // File mode, nothing open: monitoring opens the engine with one silent stem and the input.
        await monitor.SetAsync(new MonitorChange(On: true, GainDb: MonitorDb));
        Assert.Equal(1, rig.Audio.OpenConfig!.StemCount);
        Assert.Equal("fake-in", rig.Audio.OpenConfig.InputDeviceId);

        rig.Start();

        // Live mode kept the input, reopened the engine for the stems, and monitoring is still on.
        Assert.Equal(PlayerMode.Live, rig.Player.Current.Mode);
        Assert.Equal(rig.Stems, rig.Audio.OpenConfig!.StemCount);
        Assert.Equal("fake-in", rig.Audio.OpenConfig.InputDeviceId);
        Assert.True(rig.Player.Current.Monitor.On);
        Assert.Equal(MonitorDb, rig.Player.Current.Monitor.GainDb, 4);
        Assert.True(rig.Audio.IsStarted);

        var run = new Run(rig);
        run.For(rig.Delay.Seconds + 1.0);
        var tap = rig.Tap;
        Assert.Equal(run.Frames, tap.Length / 2);

        // Sample for sample: the input from frame 0, the stems from frame D, nothing late, nothing dropped.
        var expected = ExpectedTap(rig, run.Frames, _ => true);
        AssertTap(expected, tap, "live with monitoring from the start");
        Assert.True(Energy(rig.Expected(-rig.D, (int)run.Frames), rig.D, run.Frames) > 1, "the stems should have sounded after D");
        Assert.Equal(0, rig.Player.Current.Live!.LateWindows);
        Assert.Equal(0, rig.Audio.Clock.Underruns);
        Assert.Equal(rig.Delay.Seconds, rig.Player.Current.Live!.DelaySeconds, 6); // the delay did not move
    }

    [Fact]
    public async Task Turning_monitoring_on_during_a_live_session_reopens_the_audio_at_the_live_edge_without_a_repeat()
    {
        using var rig = new LiveRig(LiveSessionTests.Music(5, seed: 4));
        var monitor = MonitorFor(rig);
        rig.Start();
        Assert.Null(rig.Audio.OpenConfig!.InputDeviceId); // live mode alone never opens the microphone

        var run = new Run(rig);
        run.For(rig.Delay.Seconds + 0.5);
        long onAt = run.Frames;

        await monitor.SetAsync(new MonitorChange(On: true, GainDb: MonitorDb));
        Assert.Equal("fake-in", rig.Audio.OpenConfig!.InputDeviceId);
        Assert.Equal(PlayerMode.Live, rig.Player.Current.Mode);
        Assert.Equal(PlayerStatus.Playing, rig.Player.Current.Status);

        // The reopened device starts on silence; once it plays, the stems rejoin the live edge as it is then.
        run.For(0.01);
        long primeFrames = run.Frames - onAt;
        long edge = rig.Player.Current.PositionSamples;
        Assert.Equal(rig.Session.LiveEdge, edge);
        AssertSmallRejoin(edge, run.Frames, rig.D);

        run.For(0.99);
        var tap = rig.Tap;
        Assert.Equal(run.Frames, tap.Length / 2);

        // The stems resume at the live edge after the device's first period of silence and carry on from there, with
        // the input joining at the switch and nothing else skipped or repeated.
        var expected = ExpectedTap(rig, run.Frames, k => k >= onAt, onAt, edge, primeFrames);
        AssertTap(expected, tap, "monitoring turned on mid-session");
        Assert.True(Energy(rig.Expected(-rig.D, (int)run.Frames), onAt, run.Frames) > 1, "the stems should sound after the reopen");
        Assert.Equal(0, rig.Player.Current.Live!.LateWindows);
        Assert.Equal(rig.Delay.Seconds, rig.Player.Current.Live!.DelaySeconds, 6);
    }

    [Fact]
    public async Task Turning_monitoring_off_during_a_live_session_closes_the_input_and_the_stems_play_on()
    {
        using var rig = new LiveRig(LiveSessionTests.Music(5, seed: 5));
        var monitor = MonitorFor(rig);
        await monitor.SetAsync(new MonitorChange(On: true, GainDb: MonitorDb));
        rig.Start();

        var run = new Run(rig);
        run.For(rig.Delay.Seconds + 0.5);
        long offAt = run.Frames;

        await monitor.SetAsync(new MonitorChange(On: false));
        Assert.Null(rig.Audio.OpenConfig!.InputDeviceId); // the microphone indicator goes out
        Assert.False(rig.Player.Current.Monitor.On);
        Assert.Equal(PlayerStatus.Playing, rig.Player.Current.Status);

        run.For(0.01);
        long primeFrames = run.Frames - offAt;
        long edge = rig.Player.Current.PositionSamples;
        AssertSmallRejoin(edge, run.Frames, rig.D);

        run.For(0.99);
        var tap = rig.Tap;
        AssertTap(ExpectedTap(rig, run.Frames, k => k < offAt, offAt, edge, primeFrames), tap, "monitoring turned off mid-session");
        Assert.Equal(0, rig.Player.Current.Live!.LateWindows);
    }

    [Fact]
    public async Task Leaving_live_mode_with_monitoring_on_keeps_the_input_audible_and_plays_no_stale_stems()
    {
        using var rig = new LiveRig(LiveSessionTests.Music(5, seed: 6));
        var monitor = MonitorFor(rig);
        await monitor.SetAsync(new MonitorChange(On: true, GainDb: MonitorDb));
        rig.Start();
        var run = new Run(rig);
        run.For(rig.Delay.Seconds + 0.6);
        long exitAt = run.Frames;

        rig.Player.ExitLive();
        Assert.Equal(PlayerMode.File, rig.Player.Current.Mode);
        Assert.Null(rig.Player.Current.Live);
        Assert.True(rig.Player.Current.Monitor.On);       // monitoring is the player's, not the session's
        Assert.True(rig.Audio.IsStarted);                  // the device keeps running so you still hear yourself
        Assert.Equal("fake-in", rig.Audio.OpenConfig!.InputDeviceId);

        // Time passes with no session: only the input is heard; the stems that were queued ahead are gone.
        for (int i = 0; i < 50; i++)
        {
            rig.Audio.PushInput(Input(exitAt + i * 441, 441));
            rig.Clock.Advance(TimeSpan.FromMilliseconds(10));
            rig.Player.Pump();
        }
        var tap = rig.Tap;
        long total = exitAt + 50 * 441;
        Assert.Equal(total, tap.Length / 2);
        for (long k = exitAt; k < total; k++)
            for (int c = 0; c < 2; c++)
                Assert.True(Math.Abs(tap[k * 2 + c] - RecorderRig.InputValue(k, c) * MonitorGain) <= Tolerance,
                    $"frame {k} channel {c} after leaving live mode is not just the input");
        // And up to the exit the whole run was as it should be.
        AssertTap(ExpectedTap(rig, exitAt, _ => true), tap[..(int)(exitAt * 2)], "before leaving live mode");
    }

    [Fact]
    public async Task Entering_live_mode_with_a_changed_monitor_gain_uses_the_new_gain_on_the_first_frame()
    {
        using var rig = new LiveRig(LiveSessionTests.Music(3, seed: 8));
        var monitor = MonitorFor(rig);
        await monitor.SetAsync(new MonitorChange(On: true, GainDb: 0));
        await monitor.SetAsync(new MonitorChange(GainDb: MonitorDb)); // while the engine is open: no reopen, just the fader
        rig.Start();
        var run = new Run(rig);
        run.For(0.5);
        AssertTap(ExpectedTap(rig, run.Frames, _ => true), rig.Tap, "gain set before the capture started");
    }
}
