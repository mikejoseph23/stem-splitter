using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Library;
using StemSplitter.Core.Localization;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Commands;

/// <summary>
/// Writes the stems of a finished library track to files: <c>&lt;output&gt;/&lt;name&gt;/&lt;stem&gt;.wav</c> (or
/// <c>.m4a</c>, <c>.mp3</c>), the layout the Python <c>stem-split</c> writes. Used by <c>split</c> and <c>export</c>. The
/// stems are the plain separated stems: no fader, mute, speed or transpose is applied. Or the chosen stems added up in one
/// file, <c>&lt;output&gt;/&lt;name&gt;/&lt;name&gt; (no vocals).wav</c>, named by <see cref="MixFileName"/>.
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
    /// Writes the chosen stems (all when <paramref name="stems"/> is null or empty, less those in <paramref name="except"/>)
    /// and returns the files, in stem order: one for each stem, or a single one with <paramref name="mix"/>.
    /// </summary>
    /// <exception cref="CommandException">A stem name is not one of the track's, no stem is left, or the folder cannot be made.</exception>
    /// <exception cref="CommandException">M4A was asked for where the OS has no AAC encoder.</exception>
    public IReadOnlyList<string> Export(string trackId, string outputRoot, string folderName, ExportFormat format,
        IReadOnlyCollection<string>? stems, CommandContext context, IReadOnlyCollection<string>? except = null, bool mix = false)
    {
        if (format == ExportFormat.M4a && !_platform.M4a.Supported)
            throw new CommandException(_platform.M4a.Reason ?? CoreText.Get("Encoder.NoM4a"));
        var info = _library.Info(trackId);
        var wanted = Choose(info.Sources, stems, except);

        string folder = FolderPath(outputRoot, folderName);
        try { Directory.CreateDirectory(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CommandException(CoreText.Format("Export.FolderFailed", folder, ex.Message), ex);
        }

        if (mix) return [WriteMix(info, wanted, folder, MixFileName.For(folderName, info.Sources, wanted, format), format, context)];

        var files = new List<string>();
        string extension = format.Extension();
        for (int i = 0; i < wanted.Count; i++)
        {
            context.Ct.ThrowIfCancellationRequested();
            string stem = wanted[i];
            string path = StemPath(outputRoot, folderName, stem, format);
            context.Report(CoreText.Format("Export.Writing", $"{stem}.{extension}"), (double)i / wanted.Count);
            if (format == ExportFormat.Wav) _library.ExportStemWav(trackId, stem, path, context.Ct);
            else Encode(_library.ReadStemBlocks(trackId, stem), info.Channels, info.SampleRate, path, format, context.Ct);
            files.Add(path);
        }
        context.Report(CoreText.Get("Export.Done"), 1);
        return files;
    }

    /// <summary>The stems asked for, in the track's order: <paramref name="stems"/> (all when null or empty) without <paramref name="except"/>.</summary>
    /// <exception cref="CommandException">A name is not one of the track's stems, or none is left.</exception>
    private static List<string> Choose(IReadOnlyList<string> sources, IReadOnlyCollection<string>? stems, IReadOnlyCollection<string>? except)
    {
        string Match(string requested) =>
            sources.FirstOrDefault(s => string.Equals(s, requested, StringComparison.OrdinalIgnoreCase))
            ?? throw new CommandException(CoreText.Format("Command.NoSuchStem", requested, string.Join(", ", sources)));

        var wanted = stems is { Count: > 0 } ? stems.Select(Match).ToHashSet() : [.. sources];
        wanted.ExceptWith((except ?? []).Select(Match).ToList());
        if (wanted.Count == 0) throw new CommandException(CoreText.Get("Export.NothingLeft"));
        return sources.Where(wanted.Contains).ToList();
    }

    /// <summary>
    /// Adds the stems up in one file. The song is read twice: once for the peak, then to write it. A sum over full scale is
    /// lowered as a whole, just enough to fit; any other is written at its own level.
    /// </summary>
    private string WriteMix(TrackInfo info, IReadOnlyCollection<string> stems, string folder, string fileName, ExportFormat format, CommandContext context)
    {
        string path = Path.Combine(folder, fileName);
        string message = CoreText.Format("Export.Writing", fileName);
        context.Report(message, 0);
        long samples = 0;
        int percent = 0;
        void Advance(int count)
        {
            context.Ct.ThrowIfCancellationRequested();
            samples += count;
            int now = (int)(samples * 100 / (info.NumSamples * 2 * 2)); // stereo, read twice
            if (now == percent) return;
            percent = now;
            context.Report(message, now / 100.0);
        }

        float peak = 0;
        foreach (var block in _library.ReadMixBlocks(info.Id, stems))
        {
            foreach (float sample in block.Span) peak = Math.Max(peak, Math.Abs(sample));
            Advance(block.Length);
        }

        IEnumerable<ReadOnlyMemory<float>> Leveled()
        {
            float gain = 1 / Math.Max(peak, 1);
            float[] scaled = [];
            foreach (var block in _library.ReadMixBlocks(info.Id, stems))
            {
                if (scaled.Length < block.Length) scaled = new float[block.Length];
                for (int i = 0; i < block.Length; i++) scaled[i] = block.Span[i] * gain;
                yield return scaled.AsMemory(0, block.Length);
                Advance(block.Length);
            }
        }

        if (format == ExportFormat.Wav) StemLibrary.ExportWav(Leveled(), info.NumSamples, 2, info.SampleRate, path, context.Ct);
        else Encode(Leveled(), 2, info.SampleRate, path, format, context.Ct);
        context.Report(CoreText.Get("Export.Done"), 1);
        return path;
    }

    private void Encode(IEnumerable<ReadOnlyMemory<float>> blocks, int channels, int sampleRate, string path, ExportFormat format, CancellationToken ct)
    {
        if (format == ExportFormat.Mp3)
        {
            _encoder.EncodeMp3(blocks, channels, sampleRate, path, ct: ct);
            return;
        }
        try { _platform.EncodeM4a(blocks, channels, sampleRate, path, ct); }
        catch (IOException ex) { throw new CommandException(ex.Message, ex); }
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
