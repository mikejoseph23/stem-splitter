using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Audio;

/// <summary>
/// Reads a song's title and artist and builds its display name, by the same <c>decoder</c> setting as decoding: the
/// built-in decoder reads the file's own tags; ffmpeg's <c>ffprobe</c> reads them when it is the choice, or in Automatic
/// when the built-in decoder found none and <c>ffprobe</c> is installed. Never throws: no tags is a normal answer.
/// </summary>
public sealed class TrackTagReader
{
    private readonly Func<DecoderMode> _mode;
    private readonly IPlatformDecoder _platform;
    private readonly FfmpegProbe _probe;
    private readonly IToolLocator _tools;

    /// <summary>Builds a reader; <paramref name="mode"/> is asked at every read.</summary>
    public TrackTagReader(Func<DecoderMode> mode, IPlatformDecoder platform, FfmpegProbe probe, IToolLocator tools)
    {
        _mode = mode;
        _platform = platform;
        _probe = probe;
        _tools = tools;
    }

    /// <summary>The <c>title</c> and <c>artist</c> tags of a file, or <see cref="TrackTags.Empty"/>.</summary>
    public TrackTags ReadTags(string path, CancellationToken ct = default)
    {
        var mode = _mode();
        if (mode != DecoderMode.Ffmpeg && _platform.Availability.Supported)
        {
            var tags = SafeBuiltIn(path);
            if (!string.IsNullOrEmpty(tags.Title) || mode == DecoderMode.BuiltIn) return tags;
        }
        if (mode == DecoderMode.BuiltIn || _tools.FFprobe.Path is null && _tools.FFmpeg.Path is null) return TrackTags.Empty;
        return _probe.ProbeTags(path, ct);
    }

    /// <summary>The display name: <c>Artist - Title</c>, the title alone, or the file name without its extension.</summary>
    public string TrackLabel(string path, string filename, CancellationToken ct = default) =>
        FfmpegProbe.LabelFor(ReadTags(path, ct), filename);

    private TrackTags SafeBuiltIn(string path)
    {
        try { return _platform.ReadTags(path); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return TrackTags.Empty; }
    }
}
