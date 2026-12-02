using StemSplitter.Core.Audio;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Recording;

/// <summary>What <see cref="Mp3Converter.ConvertAsync"/> did.</summary>
/// <param name="Path">The MP3 file, or null when it could not be made.</param>
/// <param name="Error">One sentence saying why there is no MP3, or null.</param>
public sealed record Mp3Outcome(string? Path, string? Error);

/// <summary>
/// Makes an MP3 copy of a recording through the user's <c>ffmpeg</c> (a separate program). The WAV is never touched: when
/// ffmpeg is missing or fails, the outcome says why and the WAV stays as the recording.
/// </summary>
public sealed class Mp3Converter
{
    private readonly IToolLocator _tools;
    private readonly IProcessRunner _runner;

    /// <summary>Builds a converter over the located tools.</summary>
    public Mp3Converter(IToolLocator tools, IProcessRunner runner)
    {
        _tools = tools;
        _runner = runner;
    }

    /// <summary>The <c>ffmpeg</c> arguments: the WAV in, a 320 kbit/s MP3 out.</summary>
    public static IReadOnlyList<string> Arguments(string wav, string mp3) => new[]
    {
        "-nostdin", "-v", "error", "-y", "-i", wav,
        "-codec:a", "libmp3lame", "-b:a", "320k", "-f", "mp3", mp3,
    };

    /// <summary>
    /// Converts <paramref name="wavPath"/> to an MP3 beside it with the same name. Written under a temporary name and
    /// renamed when ffmpeg succeeds, so a failure never leaves a partial MP3.
    /// </summary>
    public async Task<Mp3Outcome> ConvertAsync(string wavPath, CancellationToken ct = default)
    {
        string mp3 = System.IO.Path.ChangeExtension(wavPath, ".mp3");
        string temp = mp3 + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            string ffmpeg;
            try { ffmpeg = FfmpegTools.RequireFFmpeg(_tools); }
            catch (FfmpegNotFoundException ex) { return new Mp3Outcome(null, $"The MP3 copy was not made: {ex.Message}"); }

            ProcessResult result;
            try { result = await _runner.RunAsync(new ProcessSpec(ffmpeg, Arguments(wavPath, temp)), ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return new Mp3Outcome(null, $"The MP3 copy was not made: ffmpeg could not be run ({ex.Message}). The WAV file is saved.");
            }
            if (result.ExitCode != 0 || !File.Exists(temp))
            {
                string detail = result.StandardError.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "ffmpeg exited with an error";
                if (detail.Contains("libmp3lame", StringComparison.OrdinalIgnoreCase) || detail.Contains("Unknown encoder", StringComparison.OrdinalIgnoreCase))
                    detail = "this ffmpeg build has no MP3 encoder (libmp3lame)";
                return new Mp3Outcome(null, $"The MP3 copy was not made: {detail}. The WAV file is saved.");
            }
            File.Move(temp, mp3, overwrite: true);
            return new Mp3Outcome(mp3, null);
        }
        finally
        {
            try { File.Delete(temp); } catch (IOException) { /* nothing to clean */ }
        }
    }
}
