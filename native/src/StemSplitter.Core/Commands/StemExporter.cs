using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Library;
using StemSplitter.Core.Localization;

namespace StemSplitter.Core.Commands;

/// <summary>
/// Writes the stems of a finished library track to files: <c>&lt;output&gt;/&lt;name&gt;/&lt;stem&gt;.wav</c> (or
/// <c>.mp3</c>), the layout the Python <c>stem-split</c> writes. Used by <c>split</c> and <c>export</c>.
/// </summary>
public sealed class StemExporter
{
    private readonly StemLibrary _library;
    private readonly FfmpegEncoder _encoder;

    /// <summary>Builds the exporter.</summary>
    public StemExporter(StemLibrary library, FfmpegEncoder encoder)
    {
        _library = library;
        _encoder = encoder;
    }

    /// <summary>
    /// Writes the chosen stems (all when <paramref name="stems"/> is null or empty) and returns the files, in stem order.
    /// </summary>
    /// <exception cref="CommandException">A stem name is not one of the track's, or the folder cannot be made.</exception>
    public IReadOnlyList<string> Export(string trackId, string outputRoot, string folderName, bool mp3,
        IReadOnlyCollection<string>? stems, CommandContext context)
    {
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

        string folder = Path.Combine(Path.GetFullPath(outputRoot), SafeName(folderName));
        try { Directory.CreateDirectory(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CommandException(CoreText.Format("Export.FolderFailed", folder, ex.Message), ex);
        }

        var files = new List<string>();
        string extension = mp3 ? "mp3" : "wav";
        for (int i = 0; i < wanted.Count; i++)
        {
            context.Ct.ThrowIfCancellationRequested();
            string stem = wanted[i];
            string path = Path.Combine(folder, $"{SafeName(stem)}.{extension}");
            context.Report(CoreText.Format("Export.Writing", $"{stem}.{extension}"), (double)i / wanted.Count);
            if (mp3)
                _encoder.EncodeMp3(_library.ReadStemBlocks(trackId, stem), info.Channels, info.SampleRate, path, ct: context.Ct);
            else
                _library.ExportStemWav(trackId, stem, path, context.Ct);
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
