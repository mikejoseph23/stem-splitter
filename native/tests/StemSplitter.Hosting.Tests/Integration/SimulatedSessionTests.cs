#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Buffers.Binary;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Live;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Tests;

namespace StemSplitter.Hosting.Tests.Integration;

/// <summary>
/// A whole live session through the host's command bus on the fake audio device and the manual clock: capture starts,
/// the mixer moves, monitoring comes on with a fake input, a recording runs across the moment the stems begin to sound,
/// and the recorded file is checked against the mix worked out from the source audio, sample for sample.
/// </summary>
/// <remarks>
/// <para>The source is a deterministic signal, the fake model's stems are the mix divided by four, and the fake engine
/// applies a command at the exact frame the clock has reached, so the expected file is closed-form: for output frame
/// <c>k</c> of the recording the stems carry source sample <c>p0 + k</c> (<c>p0</c> is the session position when the
/// recording began, negative until <c>D</c> has passed) at the gains in force, shifted later by the alignment, plus the
/// input at the monitor gain with no shift.</para>
/// <para>The session's pump and worker run on their own threads, so each 100 ms step of the clock waits until they have
/// caught up before the next one (<see cref="SimulatedSession.AdvanceAsync"/>); a late window or an underrun would break
/// the sample comparison and is asserted away first.</para>
/// </remarks>
public class SimulatedSessionTests
{
    [Fact]
    public async Task A_full_session_through_the_host_records_the_expected_mix()
    {
        await using var rig = await CommandRig.StartAsync(captureSources: true);
        var script = new SimulatedSession(rig, SimulatedSession.Signal(30));
        rig.App.Host.Get<FakeCaptureProvider>().Audio = script.Source;

        await script.RunAsync(() => rig.Ok<CaptureStartResult>("capture.start", new { app = "Tone Player" }));
    }
}

/// <summary>The same session, started with <c>capture.start --simulate</c> on a WAV file. Needs the real <c>ffmpeg</c> to decode it.</summary>
[Slow]
public class SimulatedSessionSlowTests
{
    [Fact]
    public async Task A_full_session_started_with_simulate_records_the_expected_mix()
    {
        await using var rig = await CommandRig.StartAsync();
        var script = new SimulatedSession(rig, SimulatedSession.Signal(30));
        string wav = Path.Combine(rig.Temp, "source.wav");
        SimulatedSession.WritePcm16(wav, script.Source);

        var started = await script.RunAsync(() => rig.Ok<CaptureStartResult>("capture.start", new { simulate = wav }));
        Assert.Equal("simulate", started.Kind);
        Assert.Equal("source", started.Source);
    }
}

/// <summary>The scripted session and its closed-form check, shared by the fast and the slow variant.</summary>
internal sealed class SimulatedSession
{
    public const int Rate = 44100;
    public const int Step = Rate / 10;                       // one step of the clock: 100 ms
    private const double HalfDb = -6.020599913279624;        // a gain of exactly 0.5
    private const float Half = 0.5f;
    private const int Shift = Rate / 100;                    // record.start --latency-ms 10: 441 frames
    private const float Tolerance = 3e-6f;
    private const int CaptureSlack = 2048;                  // what the capture count may trail the clock by: the resampler holds a few hundred frames back

    private readonly CommandRig _rig;
    private readonly ManualClock _clock;
    private readonly FakeAudioEngine _engine;
    private long _frames;                                     // clock frames since the capture began
    private long _inputIndex;

    public SimulatedSession(CommandRig rig, float[] source)
    {
        _rig = rig;
        Source = source;
        _clock = rig.App.Host.Get<ManualClock>();
        _engine = rig.App.Host.Get<FakeAudioEngine>();
    }

    /// <summary>The captured audio, interleaved stereo at 44.1 kHz.</summary>
    public float[] Source { get; }

    /// <summary>Source sample <paramref name="q"/> as the stems carry it: a multiple of 1/256, so every sum below is exact.</summary>
    public static float Sample(long q, int channel) => (((q * 7 + channel * 3) % 64) - 32) / 256f;

    /// <summary>The input device's sample at frame <paramref name="j"/> after the recording began: a multiple of 1/128.</summary>
    public static float Input(long j, int channel) => (((j * 11 + channel * 5) % 64) - 32) / 128f;

    public static float[] Signal(double seconds)
    {
        long n = (long)Math.Round(seconds * Rate);
        var data = new float[n * 2];
        for (long q = 0; q < n; q++)
        {
            data[q * 2] = Sample(q, 0);
            data[q * 2 + 1] = Sample(q, 1);
        }
        return data;
    }

    /// <summary>A 16-bit PCM WAV that ffmpeg decodes to exactly <paramref name="interleaved"/> (multiples of 1/256 are whole int16 steps).</summary>
    public static void WritePcm16(string path, float[] interleaved)
    {
        var bytes = new byte[44 + interleaved.Length * 2];
        "RIFF"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length - 8);
        "WAVEfmt "u8.CopyTo(bytes.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(22), 2);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(24), Rate);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(28), Rate * 4);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(32), 4);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(34), 16);
        "data"u8.CopyTo(bytes.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(40), interleaved.Length * 2);
        for (int i = 0; i < interleaved.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(44 + i * 2), (short)Math.Round(interleaved[i] * 32768f));
        File.WriteAllBytes(path, bytes);
    }

    /// <summary>
    /// Moves the clock by <paramref name="steps"/> steps of 100 ms, feeding the fake input device one step of its signal
    /// first, and after each step waits until the capture pump, the model worker and the player's feeder have caught up.
    /// </summary>
    public async Task AdvanceAsync(int steps)
    {
        var session = _rig.App.Host.Get<CaptureController>().Session ?? throw new InvalidOperationException("no capture is running");
        for (int i = 0; i < steps; i++)
        {
            var input = new float[Step * 2];
            for (int f = 0; f < Step; f++)
                for (int c = 0; c < 2; c++) input[f * 2 + c] = Input(_inputIndex + f, c);
            _engine.PushInput(input);
            _inputIndex += Step;

            _clock.Advance(TimeSpan.FromMilliseconds(100));
            _frames += Step;

            var deadline = DateTime.UtcNow.AddSeconds(20);
            // The pump reads what arrived (the resampler keeps a few hundred frames back).
            while (session.CapturedSamples < _frames - CaptureSlack) await Pause(deadline, $"the capture pump to read the audio that arrived (captured {session.CapturedSamples} of {_frames} frames)");
            // The worker has run every window that is complete: the count has stopped moving.
            long windows = -1;
            int steady = 0;
            while (steady < 3)
            {
                long now = session.Stats.WindowsRun;
                steady = now == windows ? steady + 1 : 0;
                windows = now;
                await Pause(deadline, "the model worker to finish its windows");
            }
            // The feeder has topped the output queue up again.
            while (_engine.QueuedFrames < Rate / 5) await Pause(deadline, "the player to refill the output queue");
        }
    }

    private static async Task Pause(DateTime deadline, string what)
    {
        Assert.True(DateTime.UtcNow < deadline, $"timed out waiting for {what}");
        await Task.Delay(3);
    }

    /// <summary>The session: two seconds of live audio, monitoring on, a recording across the arrival of the stems, mixer moves, stop.</summary>
    public async Task<CaptureStartResult> RunAsync(Func<Task<CaptureStartResult>> start)
    {
        var player = _rig.App.Host.Get<StemPlayer>();

        var started = await start();
        long d = _rig.App.Host.Get<CaptureController>().Session!.Delay.Samples;
        Assert.Equal(PlayerMode.Live, player.Current.Mode);
        // The master fader is set once, before anything is recorded (the recorder rebuilds the monitor part from the gain it reads).
        await _rig.Ok<MixerResult>("master.gain", new { db = HalfDb });

        await AdvanceAsync(20);                                                            // t = 2.0 s
        var session = _rig.App.Host.Get<CaptureController>().Session!;
        long reopenFrame = _frames;
        long reopenEdge = session.LiveEdge;                                                // the engine reopens here and rejoins the live edge
        var monitor = await _rig.Ok<MonitorSetResult>("monitor.set", new { device = "Fake Input", on = true, gainDb = HalfDb });
        Assert.True(monitor.On);
        Assert.Equal("fake-in", _engine.OpenConfig!.InputDeviceId);                        // the engine reopened with the input
        Assert.Equal(PlayerMode.Live, player.Current.Mode);

        await AdvanceAsync(10);                                                            // t = 3.0 s
        var begun = await _rig.Ok<RecordResult>("record.start", new { latencyMs = 10 });
        _inputIndex = 0;                                                                   // ResetTaps: the input tap starts here
        long recStartFrame = _frames;
        long p0 = reopenEdge + (recStartFrame - reopenFrame);                              // session sample at recording frame 0 (the position shows 0 until D has passed)
        // D behind the capture, give or take what the reopen did at the live edge (the resampler holds a few hundred frames back).
        Assert.InRange(p0, recStartFrame - d - CaptureSlack, recStartFrame - d + CaptureSlack);
        Assert.True(player.Current.Recording.Active);

        // The mixer moves while it records: drums mute at 8.5 s and back at 11.0 s; vocals to half at 12.0 s.
        var gainEvents = new List<(long Frame, int Stem, float Gain)>();
        async Task Until(double seconds) => await AdvanceAsync((int)Math.Round(seconds * 10) - (int)(_frames / Step));
        await Until(8.5);
        await _rig.Ok<MixerResult>("stem.mute", new { stem = "drums", on = true });
        gainEvents.Add((_frames - recStartFrame, 0, 0f));
        await Until(11.0);
        await _rig.Ok<MixerResult>("stem.mute", new { stem = "drums", on = false });
        gainEvents.Add((_frames - recStartFrame, 0, 1f));
        await Until(12.0);
        await _rig.Ok<MixerResult>("stem.gain", new { stem = "vocals", db = HalfDb });
        gainEvents.Add((_frames - recStartFrame, 3, Half));
        await Until(15.5);

        // Nothing was late, nothing ran dry: the precondition for comparing samples.
        var live = player.Current.Live!;
        Assert.Equal(0, live.LateWindows);
        Assert.Equal(0, _engine.Clock.Underruns);
        Assert.True(live.AtLiveEdge);
        long tapFrames = _frames - recStartFrame;

        var stopped = await _rig.Ok<RecordResult>("record.stop");
        Assert.Equal(begun.Path, stopped.Path);
        Assert.True(stopped.Aligned);
        Assert.Equal(10.0, stopped.ShiftMs, 1);

        var file = ReadWav24(stopped.Path!);
        Assert.Equal(tapFrames + Shift, file.Length / 2);                                  // the stems' tail is not cut

        // The expected file: stems at the gains in force, shifted by 10 ms; the input where it was played.
        float[] gains = [1f, 1f, 1f, 1f];
        int next = 0;
        var expected = new float[(tapFrames + Shift) * 2];
        var stemPart = new float[tapFrames * 2];
        float stemSoundedBefore = 0;
        for (long k = 0; k < tapFrames; k++)
        {
            while (next < gainEvents.Count && gainEvents[next].Frame <= k)
            {
                gains[gainEvents[next].Stem] = gainEvents[next].Gain;
                next++;
            }
            long q = p0 + k;
            for (int c = 0; c < 2; c++)
            {
                double mix = q >= 0 && q < Source.Length / 2 ? Sample(q, c) : 0.0;
                double stems = 0;
                for (int s = 0; s < 4; s++) stems += mix / 4 * gains[s];
                stemPart[k * 2 + c] = (float)(stems * Half);                              // master at one half
                stemSoundedBefore = Math.Max(stemSoundedBefore, Math.Abs(stemPart[k * 2 + c]));
            }
        }
        for (long j = 0; j < tapFrames + Shift; j++)
            for (int c = 0; c < 2; c++)
            {
                double value = 0;
                if (j - Shift >= 0 && j - Shift < tapFrames) value += stemPart[(j - Shift) * 2 + c];
                if (j < tapFrames) value += Input(j, c) * Half * Half;                      // master times monitor gain
                expected[j * 2 + c] = (float)value;
            }

        Assert.True(stemSoundedBefore > 0.01f, "the stems should have sounded during the recording");
        for (int i = 0; i < expected.Length; i++)
            Assert.True(Math.Abs(expected[i] - file[i]) <= Tolerance,
                $"recorded frame {i / 2} channel {i % 2}: expected {expected[i]}, the file has {file[i]} " +
                $"(stems begin at frame {Math.Max(0, -p0)}, mixer moves at {string.Join(", ", gainEvents.Select(g => g.Frame))})");

        // Stop: the same host, back to nothing open, the session handed over cleanly.
        var ended = await _rig.Ok<CaptureStopResult>("capture.stop");
        Assert.InRange(ended.SecondsCaptured, 15.4, 15.6);
        Assert.Equal(0, ended.LateWindows);
        Assert.Null(ended.Kept);
        var after = player.Current;
        Assert.Equal(PlayerMode.File, after.Mode);
        Assert.True(after.Monitor.On);                                                      // monitoring is the player's, not the session's
        Assert.False(after.Recording.Active);
        return started;
    }

    /// <summary>The samples of a 24-bit WAV as floats, header checked.</summary>
    private static float[] ReadWav24(string path)
    {
        var bytes = File.ReadAllBytes(path);
        Assert.True(bytes.Length >= 44, "the recording is shorter than a WAV header");
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal(24, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(34)));
        Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(22)));
        Assert.Equal((uint)Rate, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(24)));
        Assert.Equal((uint)(bytes.Length - 44), BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(40)));
        var samples = new float[(bytes.Length - 44) / 3];
        for (int i = 0; i < samples.Length; i++)
        {
            int at = 44 + i * 3;
            int v = bytes[at] | (bytes[at + 1] << 8) | (bytes[at + 2] << 16);
            samples[i] = ((v << 8) >> 8) / 8388608f;
        }
        return samples;
    }
}
