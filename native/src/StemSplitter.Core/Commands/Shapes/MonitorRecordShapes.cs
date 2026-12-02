namespace StemSplitter.Core.Commands.Shapes;

// Argument and result records for monitor.set, record.start and record.stop (the camelCase wire names are the ones the
// UI's UiCommandShapes expect: device, on, gainDb; path).

/// <summary><c>monitor.set</c>: only the members given are changed.</summary>
public sealed record MonitorSetArgs
{
    [CommandArg("on or off. Leave out to keep it as it is.", Position = 0)]
    public bool? On { get; init; }

    [CommandArg("The input device, by name or id (see devices list --kind input); \"default\" is the system default.", Short = "d")]
    public string? Device { get; init; }

    [CommandArg("The monitor level in dB, +6 to -60 (-60 is silence).", Short = "g")]
    public double? GainDb { get; init; }
}

/// <summary><c>monitor.set</c>.</summary>
/// <param name="Device">The input device's name, or null for the system default.</param>
/// <param name="On">Whether monitoring is on.</param>
/// <param name="GainDb">The monitor level.</param>
/// <param name="Microphone">The microphone permission: <c>granted</c>, <c>denied</c>, <c>notDetermined</c>, <c>unknown</c> or <c>unsupported</c>.</param>
public sealed record MonitorSetResult(string? Device, bool On, double GainDb, string Microphone);

/// <summary><c>record.start</c>.</summary>
public sealed record RecordStartArgs
{
    [CommandArg("A name for the file, after the time. The track title or the live source by default.", Short = "n")]
    public string? Label { get; init; }

    [CommandArg("The delay between the music and your playing in milliseconds, instead of the one the audio system reports.")]
    public double? LatencyMs { get; init; }
}

/// <summary><c>record.stop</c>.</summary>
public sealed record RecordStopArgs
{
    [CommandArg("Also make an MP3 copy with ffmpeg. The WAV file is always kept.")]
    public bool Mp3 { get; init; }

    [CommandArg("Show the file in the file manager.")]
    public bool Reveal { get; init; }
}

/// <summary><c>record.start</c> and <c>record.stop</c>.</summary>
/// <param name="Path">The WAV file (24-bit, 44.1 kHz, stereo).</param>
/// <param name="Seconds">How much is in it (0 from <c>record.start</c>).</param>
/// <param name="Mp3Path">The MP3 copy, when one was asked for and made.</param>
/// <param name="Aligned">True when the stems were shifted to line up with what was played on the input.</param>
/// <param name="ShiftMs">How far the stems were shifted.</param>
/// <param name="Warnings">Sentences to show: why it stopped by itself, the alignment caveat, a failed MP3 copy.</param>
public sealed record RecordResult(
    string? Path,
    double Seconds = 0,
    string? Mp3Path = null,
    bool Aligned = false,
    double ShiftMs = 0,
    IReadOnlyList<string>? Warnings = null);
