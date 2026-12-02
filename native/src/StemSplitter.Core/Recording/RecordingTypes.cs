namespace StemSplitter.Core.Recording;

/// <summary>A recording could not start, or stopped by itself. The message is a sentence the user can read.</summary>
public sealed class RecordingException : Exception
{
    /// <summary>Builds the exception with the sentence to show.</summary>
    public RecordingException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// What the audio path adds between a sound and the recording of it, as the engine reports it.
/// </summary>
/// <param name="OutputSeconds">From the mixer to the speakers (the engine clock's output latency).</param>
/// <param name="InputSeconds">From the microphone to the mixer. The shim reports the input buffer; the device's own latency is not known.</param>
/// <param name="MonitorPathSeconds">
/// How far the monitor path trails the raw input tap: 0 when input and output are one device, the monitor ring's fill when
/// they are two.
/// </param>
/// <param name="SharedDevice">True when input and output are one device, so the monitor path is the raw input, frame for frame.</param>
public readonly record struct LatencyReport(double OutputSeconds, double InputSeconds, double MonitorPathSeconds = 0, bool SharedDevice = true)
{
    /// <summary>What a performer hears and plays back lags the stems by: output plus input.</summary>
    public double RoundTripSeconds => OutputSeconds + InputSeconds;
}

/// <summary>Reads the latency the audio path reports now. Implemented where the engine's own numbers are visible.</summary>
public interface ILatencySource
{
    /// <summary>The latency of the open device(s); zeros when nothing is open or nothing is reported.</summary>
    LatencyReport Read();
}

/// <summary>An <see cref="ILatencySource"/> that knows only the engine clock: output latency, and no input latency.</summary>
public sealed class ClockLatencySource : ILatencySource
{
    private readonly Platform.IAudioEngine _audio;

    /// <summary>Reads <paramref name="audio"/>'s clock.</summary>
    public ClockLatencySource(Platform.IAudioEngine audio) => _audio = audio;

    /// <inheritdoc />
    public LatencyReport Read() => new(_audio.Clock.OutputLatencySeconds, 0);
}

/// <summary>The linear gains the mixer applies to the monitor input and to the whole mix right now.</summary>
/// <param name="Master">The master fader (linear).</param>
/// <param name="Monitor">The monitor input's gain (linear); 0 while monitoring is off.</param>
public readonly record struct RecordingGains(float Master, float Monitor);

/// <summary>What <see cref="Recorder.Start"/> needs.</summary>
/// <param name="Label">The track title or source name that goes in the file name.</param>
/// <param name="Align">
/// True when the performance on the input should be lined up with the stems (the monitor was on when recording began).
/// </param>
/// <param name="Latency">The latency the shift is computed from.</param>
/// <param name="Gains">Where the recorder reads the master and monitor gains. Only used when <paramref name="Align"/> is set.</param>
public sealed record RecordRequest(string Label, bool Align, LatencyReport Latency, Func<RecordingGains>? Gains = null);

/// <summary>Where a recording stands, as <see cref="Recorder.Changed"/> reports it.</summary>
/// <param name="Active">True while recording.</param>
/// <param name="Path">The file.</param>
/// <param name="Seconds">Seconds of audio in the file so far.</param>
/// <param name="Error">Why the recording stopped by itself, or null.</param>
public sealed record RecordingProgress(bool Active, string Path, double Seconds, string? Error);

/// <summary>A finished recording.</summary>
/// <param name="Path">The WAV file. It is a complete, playable file even when <paramref name="Error"/> is set.</param>
/// <param name="Seconds">Length of the audio in the file.</param>
/// <param name="Frames">Frames (per channel) in the file.</param>
/// <param name="Error">Why it stopped by itself (disk full, device gone), or null when it was stopped on request.</param>
/// <param name="Aligned">True when the stems were shifted against the performance.</param>
/// <param name="ShiftSeconds">How far the stems were shifted (0 when not aligned).</param>
/// <param name="Note">A caveat about the alignment the user should know, or null.</param>
public sealed record RecordingResult(string Path, double Seconds, long Frames, string? Error, bool Aligned, double ShiftSeconds, string? Note);

/// <summary>Tuning for <see cref="Recorder"/>.</summary>
public sealed record RecorderOptions
{
    /// <summary>Where recordings go.</summary>
    public string Folder { get; init; } = "";

    /// <summary>How often the recorder thread empties the taps. The taps hold 4 s, so anything under a second is safe.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(20);

    /// <summary>Largest read from a tap in frames.</summary>
    public int BlockFrames { get; init; } = 4096;

    /// <summary>False to run no thread: the caller calls <see cref="Recorder.Pump"/> (tests with a manual clock).</summary>
    public bool RunThread { get; init; } = true;

    /// <summary>The zone the file name's time is shown in. Local by default; tests use UTC.</summary>
    public TimeZoneInfo TimeZone { get; init; } = TimeZoneInfo.Local;

    /// <summary>Less free space than this refuses to start (bytes).</summary>
    public long MinFreeBytes { get; init; } = 200L * 1024 * 1024;

    /// <summary>A WAV file cannot grow past 4 GiB; the recording stops cleanly this many frames short of it.</summary>
    public long MaxFrames { get; init; } = WavWriter.MaxFrames;

    /// <summary>Seconds between progress notifications while recording.</summary>
    public double ProgressSeconds { get; init; } = 1;
}
