using System.Text.Json;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Audio;

/// <summary>The title and artist tags of a media file, where present (both trimmed and non-empty).</summary>
public sealed record TrackTags(string? Title, string? Artist)
{
    /// <summary>No tags.</summary>
    public static TrackTags Empty { get; } = new(null, null);
}

/// <summary>
/// Reads tags with <c>ffprobe</c> and builds a track's display title, with the same rules as <c>probe_tags</c> and
/// <c>track_label</c> in <c>stem_splitter/audio.py</c>: <c>Artist - Title</c>, the tag title alone, else the file
/// name without its extension.
/// </summary>
public sealed class FfmpegProbe
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private readonly IToolLocator _tools;
    private readonly IProcessRunner _runner;

    /// <summary>Builds a probe over the located tools.</summary>
    public FfmpegProbe(IToolLocator tools, IProcessRunner runner)
    {
        _tools = tools;
        _runner = runner;
    }

    /// <summary>
    /// The <c>title</c> and <c>artist</c> tags of a media file. Never throws: any ffprobe failure (or a missing
    /// ffprobe) yields <see cref="TrackTags.Empty"/>, so a bad tag read cannot fail an import.
    /// </summary>
    public TrackTags ProbeTags(string path, CancellationToken ct = default)
    {
        try
        {
            var probe = FfmpegTools.RequireFFprobe(_tools);
            var spec = new ProcessSpec(probe, new[] { "-v", "error", "-show_entries", "format_tags:stream_tags", "-of", "json", path });
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(Timeout);
            var result = _runner.RunAsync(spec, timeout.Token).GetAwaiter().GetResult();
            return result.ExitCode == 0 ? ParseTags(result.StandardOutput) : TrackTags.Empty;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return TrackTags.Empty;
        }
    }

    /// <summary>The display title for a file: tags from the file, then <see cref="LabelFor"/>.</summary>
    public string TrackLabel(string path, string filename, CancellationToken ct = default) =>
        LabelFor(ProbeTags(path, ct), filename);

    /// <summary>
    /// <c>Artist - Title</c> when both tags exist, the tag title alone when only it does, otherwise the file name
    /// without its extension (<c>untitled</c> when that is empty).
    /// </summary>
    public static string LabelFor(TrackTags tags, string filename)
    {
        if (!string.IsNullOrEmpty(tags.Title))
            return string.IsNullOrEmpty(tags.Artist) ? tags.Title : $"{tags.Artist} - {tags.Title}";
        var stem = FileNames.Stem(filename);
        return stem.Length == 0 ? "untitled" : stem;
    }

    /// <summary>
    /// Merges the format-level and stream-level tags of ffprobe's JSON (keys are case-insensitive, the first value
    /// seen wins and format level comes first), falls back to <c>album_artist</c> for the artist, trims whitespace
    /// and drops empty values. Invalid JSON gives <see cref="TrackTags.Empty"/>.
    /// </summary>
    public static TrackTags ParseTags(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
            var merged = new Dictionary<string, string>(StringComparer.Ordinal);
            void Merge(JsonElement owner)
            {
                if (owner.ValueKind != JsonValueKind.Object || !owner.TryGetProperty("tags", out var tags) || tags.ValueKind != JsonValueKind.Object) return;
                foreach (var entry in tags.EnumerateObject())
                {
                    if (entry.Value.ValueKind != JsonValueKind.String) continue;
                    var value = entry.Value.GetString()!.Trim();
                    var key = entry.Name.ToLowerInvariant();
                    if (value.Length > 0 && !merged.ContainsKey(key)) merged[key] = value;
                }
            }
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return TrackTags.Empty;
            if (doc.RootElement.TryGetProperty("format", out var format)) Merge(format);
            if (doc.RootElement.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
                foreach (var stream in streams.EnumerateArray()) Merge(stream);

            merged.TryGetValue("title", out var title);
            if (!merged.TryGetValue("artist", out var artist)) merged.TryGetValue("album_artist", out artist);
            return new TrackTags(title, artist);
        }
        catch (JsonException)
        {
            return TrackTags.Empty;
        }
    }
}
