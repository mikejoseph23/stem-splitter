using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace StemSplitter.Core.Live;

/// <summary>
/// An opt-in timing log of one live session, for measuring the delay end to end (M20). It records the host clock at
/// every capture read (with how many frames the capture had delivered) and at every playhead report from the player,
/// plus the frame at which each loud click arrived in the capture. Nothing is written unless a trace path is set
/// (<see cref="LiveSessionOptions.TracePath"/>, which the <c>STEM_LIVE_TRACE</c> variable fills); a normal session pays
/// one null check per call. The file is plain text, one record per line, read back by the measurement tests.
/// </summary>
/// <remarks>
/// <para>Lines: <c>H</c> header (<c>H captureRate sessionRate delaySamples ticksPerSecond</c>), <c>P</c> a capture read
/// (<c>P tick nativeFrames sessionFrames</c>), <c>O</c> a playhead report (<c>O tick playhead restarted</c>), <c>K</c> a
/// click (<c>K tick nativeFrame</c>), <c>S</c> counters about once a second (<c>S tick corrections ratio fillError windows late</c>). Ticks are <see cref="Stopwatch.GetTimestamp"/> values.</para>
/// <para>How the two clocks are read: capture reads come every few milliseconds and the capture ring gives frames the
/// moment they arrive, so the earliest a read can be is the moment the tap delivered those frames; the lower envelope of
/// (read time minus frames over rate) is the delivery time. The player's reports come every 15 ms against an output that
/// consumes frames in device-sized chunks, and the same envelope gives the moment each frame left the output queue.</para>
/// </remarks>
public sealed class LiveTrace : IDisposable
{
    private readonly object _gate = new();
    private readonly StreamWriter _writer;
    private readonly int _captureRate;
    private long _lines;
    private long _lastClock;
    private long _nextClickFrame;
    private bool _disposed;

    private LiveTrace(StreamWriter writer, int captureRate, int sessionRate, long delaySamples)
    {
        _writer = writer;
        _captureRate = captureRate;
        _nextClickFrame = 0;
        Line($"H {captureRate.ToString(CultureInfo.InvariantCulture)} {sessionRate.ToString(CultureInfo.InvariantCulture)} {delaySamples.ToString(CultureInfo.InvariantCulture)} {Stopwatch.Frequency.ToString(CultureInfo.InvariantCulture)}");
    }

    /// <summary>The loudest sample (either channel) that counts as a click.</summary>
    public const float ClickThreshold = 0.2f;

    /// <summary>Opens a trace at <paramref name="path"/>, or returns null when no path is set.</summary>
    public static LiveTrace? Open(string? path, int captureRate, int sessionRate, long delaySamples)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16);
        return new LiveTrace(new StreamWriter(stream, new UTF8Encoding(false)), captureRate, sessionRate, delaySamples);
    }

    /// <summary>The capture delivered <paramref name="nativeFrames"/> frames so far (at the capture's rate) and the session holds <paramref name="sessionFrames"/>.</summary>
    public void Pump(long nativeFrames, long sessionFrames) =>
        Line($"P {Stopwatch.GetTimestamp().ToString(CultureInfo.InvariantCulture)} {nativeFrames.ToString(CultureInfo.InvariantCulture)} {sessionFrames.ToString(CultureInfo.InvariantCulture)}");

    /// <summary>The player reported its playhead (session samples, before the output latency).</summary>
    public void Playhead(long playhead, bool restarted) =>
        Line($"O {Stopwatch.GetTimestamp().ToString(CultureInfo.InvariantCulture)} {playhead.ToString(CultureInfo.InvariantCulture)} {(restarted ? 1 : 0)}");

    /// <summary>The session's counters, written about once a second: drift corrections, the capture ratio, queue fill error (seconds), windows run and late windows.</summary>
    public void Stats(int corrections, double ratioAdjust, double fillErrorSeconds, long windowsRun, long lateWindows) =>
        Line(string.Create(CultureInfo.InvariantCulture, $"S {Stopwatch.GetTimestamp()} {corrections} {ratioAdjust:0.00000000} {fillErrorSeconds:0.00000} {windowsRun} {lateWindows}"));

    /// <summary>
    /// Looks for clicks in a block just read from the capture (interleaved, <paramref name="channels"/> channels), whose
    /// first frame is capture frame <paramref name="firstFrame"/>, and logs each one: the first frame above
    /// <see cref="ClickThreshold"/> after at least 0.1 s of quiet.
    /// </summary>
    public void Clicks(ReadOnlySpan<float> block, int channels, long firstFrame)
    {
        int frames = block.Length / channels;
        for (int f = 0; f < frames; f++)
        {
            long frame = firstFrame + f;
            if (frame < _nextClickFrame) continue;
            bool loud = false;
            for (int c = 0; c < channels && !loud; c++) loud = Math.Abs(block[f * channels + c]) > ClickThreshold;
            if (!loud) continue;
            _nextClickFrame = frame + _captureRate / 10;
            Line($"K {Stopwatch.GetTimestamp().ToString(CultureInfo.InvariantCulture)} {frame.ToString(CultureInfo.InvariantCulture)}");
        }
    }

    private void Line(string text)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _writer.WriteLine(text);
            // Flush about once a second of host time, so a session that is killed still leaves most of its trace.
            long now = Stopwatch.GetTimestamp();
            if (++_lines % 64 == 0 && now - _lastClock > Stopwatch.Frequency)
            {
                _lastClock = now;
                _writer.Flush();
            }
        }
    }

    /// <summary>Flushes and closes the file.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _writer.Flush();
            _writer.Dispose();
        }
    }
}
