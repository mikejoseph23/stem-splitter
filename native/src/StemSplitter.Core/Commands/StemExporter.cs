using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Library;
using StemSplitter.Core.Localization;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Commands;

/// <summary>
/// Writes the stems of a finished library track to files: <c>&lt;output&gt;/&lt;name&gt;/&lt;stem&gt;.wav</c> (or
/// <c>.m4a</c>, <c>.mp3</c>), the layout the Python <c>stem-split</c> writes. Used by <c>split</c> and <c>export</c>. The
/// stems are the plain separated stems: no fader, mute, speed or transpose is applied.
/// </summary>
public sealed class StemExporter
{
    private readonly StemLibrary _library;
    private readonly FfmpegEncoder _encoder;
    private readonly IPlatformEncoder _platform;

    /// <summary>Builds the exporter: MP3 through ffmpeg, M4A through the OS encoder.</summary>
    public StemExporter(StemLibrary library, FfmpegEncoder encoder, IPlatformEncoder platform)
    {
        _library = library;
        _encoder = encoder;
        _platform = platform;
    }

    /// <summary>The path a stem is written to: <c>&lt;output&gt;/&lt;name&gt;/&lt;stem&gt;.&lt;ext&gt;</c>, each part made safe for every OS.</summary>
    public static string StemPath(string outputRoot, string folderName, string stem, ExportFormat format) =>
        Path.Combine(FolderPath(outputRoot, folderName), $"{SafeName(stem)}.{format.Extension()}");

    /// <summary>The folder an export writes into: <c>&lt;output&gt;/&lt;name&gt;</c>.</summary>
    public static string FolderPath(string outputRoot, string folderName) =>
        Path.Combine(Path.GetFullPath(outputRoot), SafeName(folderName));

    /// <summary>
    /// Writes the chosen stems (all when <paramref name="stems"/> is null or empty) and returns the files, in stem order.
    /// </summary>
    /// <exception cref="CommandException">A stem name is not one of the track's, or the folder cannot be made.</exception>
    /// <exception cref="CommandException">M4A was asked for where the OS has no AAC encoder.</exception>
    public IReadOnlyList<string> Export(string trackId, string outputRoot, string folderName, ExportFormat format,
        IReadOnlyCollection<string>? stems, CommandContext context)
    {
        if (format == ExportFormat.M4a && !_platform.M4a.Supported)
            throw new CommandException(_platform.M4a.Reason ?? CoreText.Get("Encoder.NoM4a"));
        var info = _library.Info(trackId);
        var wanted = new List<string>();
        if (stems is { Count: > 0 })
        {
            foreach (var requested in stems)
            {
                string? match = info.Sources.FirstOrDefault(s => string.Equals(s, requested, StringComparison.OrdinalIgnoreCase));
                if (match is null)
                    throw new CommandException(CoreText.Format("Command.NoSuchStem", requested, string.Join(", ", info.Sources)));
                if (!wanted.Contains(match)) wanted.Add(match);
            }
            wanted = info.Sources.Where(wanted.Contains).ToList();
        }
        else wanted.AddRange(info.Sources);

        string folder = FolderPath(outputRoot, folderName);
        try { Directory.CreateDirectory(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CommandException(CoreText.Format("Export.FolderFailed", folder, ex.Message), ex);
        }

        var files = new List<string>();
        string extension = format.Extension();
        for (int i = 0; i < wanted.Count; i++)
        {
            context.Ct.ThrowIfCancellationRequested();
            string stem = wanted[i];
            string path = StemPath(outputRoot, folderName, stem, format);
            context.Report(CoreText.Format("Export.Writing", $"{stem}.{extension}"), (double)i / wanted.Count);
            switch (format)
            {
                case ExportFormat.Mp3:
                    _encoder.EncodeMp3(_library.ReadStemBlocks(trackId, stem), info.Channels, info.SampleRate, path, ct: context.Ct);
                    break;
                case ExportFormat.M4a:
                    try { _platform.EncodeM4a(_library.ReadStemBlocks(trackId, stem), info.Channels, info.SampleRate, path, context.Ct); }
                    catch (IOException ex) { throw new CommandException(ex.Message, ex); }
                    break;
                default:
                    _library.ExportStemWav(trackId, stem, path, context.Ct);
                    break;
            }
            files.Add(path);
        }
        context.Report(CoreText.Get("Export.Done"), 1);
        return files;
    }

    /// <summary>
    /// A file name that is safe on every OS: the characters Windows forbids (and so every OS avoids) become an
    /// underscore, as do control characters, and a name that is empty or only dots becomes <c>track</c>.
    /// </summary>
    public static string SafeName(string name)
    {
        var chars = name.Select(c => c < ' ' || "\\/:*?\"<>|".Contains(c) ? '_' : c).ToArray();
        string cleaned = new string(chars).Trim().TrimEnd('.');
        return cleaned.Length == 0 || cleaned.All(c => c == '.') ? "track" : cleaned;
    }
}
