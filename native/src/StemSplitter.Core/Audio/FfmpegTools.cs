using StemSplitter.Core.Platform;
using StemSplitter.Core.Localization;

namespace StemSplitter.Core.Audio;

/// <summary>Resolved paths of the two programs the audio code runs.</summary>
internal readonly record struct FfmpegPaths(string FFmpeg, string FFprobe);

/// <summary>Finding <c>ffmpeg</c> and <c>ffprobe</c> and turning their output into readable messages.</summary>
internal static class FfmpegTools
{
    /// <summary>
    /// <c>ffmpeg</c> from the locator; <c>ffprobe</c> is the program next to it when there is one, else the locator's
    /// own answer. Throws <see cref="FfmpegNotFoundException"/> with the locator's install guidance.
    /// </summary>
    public static FfmpegPaths Resolve(IToolLocator tools) => new(RequireFFmpeg(tools), RequireFFprobe(tools));

    public static string RequireFFmpeg(IToolLocator tools)
    {
        var ffmpeg = tools.FFmpeg;
        if (ffmpeg.Path is null) throw new FfmpegNotFoundException(ffmpeg.Availability.Reason ?? CoreText.Get("Doctor.FfmpegNotFound"));
        return ffmpeg.Path;
    }

    public static string RequireFFprobe(IToolLocator tools)
    {
        var ffmpeg = tools.FFmpeg;
        if (ffmpeg.Path is not null && Path.GetDirectoryName(ffmpeg.Path) is { Length: > 0 } folder)
        {
            foreach (var name in new[] { "ffprobe", "ffprobe.exe" })
            {
                var sibling = Path.Combine(folder, name);
                if (File.Exists(sibling)) return sibling;
            }
        }
        var probe = tools.FFprobe;
        if (probe.Path is null) throw new FfmpegNotFoundException(probe.Availability.Reason ?? CoreText.Get("Tools.FfprobeNotFound"));
        return probe.Path;
    }

    /// <summary>The last non-empty line of a program's error output, or a stand-in when there is none.</summary>
    public static string LastLine(string? stderr)
    {
        if (string.IsNullOrWhiteSpace(stderr)) return "no error output";
        var lines = stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length == 0 ? "no error output" : lines[^1];
    }
}
