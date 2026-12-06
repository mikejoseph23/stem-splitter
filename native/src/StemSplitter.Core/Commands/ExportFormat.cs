using StemSplitter.Core.Localization;

namespace StemSplitter.Core.Commands;

/// <summary>The file formats stems are exported in.</summary>
public enum ExportFormat
{
    /// <summary>16-bit PCM WAV at the track's rate: full quality.</summary>
    Wav,

    /// <summary>AAC in an MPEG-4 file, with the operating system's encoder (macOS, Windows).</summary>
    M4a,

    /// <summary>MP3 through the user's ffmpeg (the CLI's <c>--mp3</c>).</summary>
    Mp3,
}

/// <summary>Names, file extensions and size estimates of the export formats.</summary>
public static class ExportFormats
{
    /// <summary>The names <c>export --format</c> accepts, in the order help lists them.</summary>
    public static IReadOnlyList<string> Names { get; } = ["wav", "m4a", "mp3"];

    /// <summary>The format's name and file extension (lower case, no dot).</summary>
    public static string Extension(this ExportFormat format) => format switch
    {
        ExportFormat.M4a => "m4a",
        ExportFormat.Mp3 => "mp3",
        _ => "wav",
    };

    /// <summary>
    /// The format a command asked for: <paramref name="name"/> when given (<c>wav</c>, <c>m4a</c> or <c>mp3</c>), else MP3 when
    /// <paramref name="mp3"/> is set, else WAV.
    /// </summary>
    /// <exception cref="CommandException">The name is not one of <see cref="Names"/>, or it contradicts <paramref name="mp3"/>.</exception>
    public static ExportFormat Parse(string? name, bool mp3 = false)
    {
        if (string.IsNullOrWhiteSpace(name)) return mp3 ? ExportFormat.Mp3 : ExportFormat.Wav;
        var format = name.Trim().ToLowerInvariant() switch
        {
            "wav" => ExportFormat.Wav,
            "m4a" or "aac" => ExportFormat.M4a,
            "mp3" => ExportFormat.Mp3,
            _ => throw new CommandException(CoreText.Format("Export.NoSuchFormat", name, string.Join(", ", Names))),
        };
        if (mp3 && format != ExportFormat.Mp3) throw new CommandException(CoreText.Format("Export.FormatAndMp3", name));
        return format;
    }

    /// <summary>The size of one 16-bit WAV file: the 44-byte header and the samples.</summary>
    public static long WavBytes(long frames, int channels) => 44 + frames * channels * 2L;

    /// <summary>
    /// About how many bytes an export writes: <paramref name="stems"/> files of <paramref name="seconds"/> each, WAV at
    /// 16 bits, M4A at <paramref name="bitsPerSecond"/>, MP3 at <see cref="Mp3BitsPerSecond"/>.
    /// </summary>
    public static long EstimateBytes(ExportFormat format, double seconds, int channels, int sampleRate, int stems, int bitsPerSecond)
    {
        if (stems <= 0 || seconds <= 0) return 0;
        long each = format == ExportFormat.Wav
            ? WavBytes((long)Math.Round(seconds * sampleRate), channels)
            : (long)Math.Round(seconds * (format == ExportFormat.Mp3 ? Mp3BitsPerSecond : bitsPerSecond) / 8.0);
        return each * stems;
    }

    /// <summary>The MP3 bitrate the exporter asks ffmpeg for, in bits per second.</summary>
    public const int Mp3BitsPerSecond = 320_000;
}
