using System.Buffers.Binary;
using System.Globalization;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Audio;

/// <summary>Writes MP3 files through the user's <c>ffmpeg</c> (libmp3lame), for exporting stems and mixes.</summary>
public sealed class FfmpegEncoder
{
    private readonly IToolLocator _tools;
    private readonly IProcessRunner _runner;

    /// <summary>Builds an encoder over the located tools.</summary>
    public FfmpegEncoder(IToolLocator tools, IProcessRunner runner)
    {
        _tools = tools;
        _runner = runner;
    }

    /// <summary>The full <c>ffmpeg</c> argument list (as <c>encode_mp3</c> in <c>audio.py</c>, plus an explicit container).</summary>
    public static IReadOnlyList<string> Mp3Arguments(int channels, int sampleRate, string bitrate, string output) => new[]
    {
        "-nostdin", "-v", "error", "-y",
        "-f", "f32le", "-ar", sampleRate.ToString(CultureInfo.InvariantCulture), "-ac", channels.ToString(CultureInfo.InvariantCulture),
        "-i", "-",
        "-codec:a", "libmp3lame", "-b:a", bitrate, "-f", "mp3",
        output,
    };

    /// <summary>Encodes a planar buffer (clamped to [-1, 1]) to an MP3 file, replacing any file already there.</summary>
    public void EncodeMp3(AudioBuffer wav, string destPath, int sampleRate = FfmpegDecoder.SampleRate, string bitrate = "320k", CancellationToken ct = default) =>
        EncodeMp3(InterleavedBlocks(wav), wav.Channels, sampleRate, destPath, bitrate, ct);

    /// <summary>
    /// Encodes interleaved float32 blocks (L R L R ... for stereo, clamped to [-1, 1]) to an MP3 file. The file is
    /// written under a temporary name and renamed when ffmpeg succeeds, so a failure never leaves a partial file.
    /// </summary>
    public void EncodeMp3(IEnumerable<ReadOnlyMemory<float>> interleavedBlocks, int channels, int sampleRate, string destPath, string bitrate = "320k", CancellationToken ct = default)
    {
        var ffmpeg = FfmpegTools.RequireFFmpeg(_tools);
        var name = Path.GetFileName(destPath);
        var temp = destPath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            using var process = _runner.Start(new ProcessSpec(ffmpeg, Mp3Arguments(channels, sampleRate, bitrate, temp)));
            string lastError = "";
            process.ErrorLine += line => { if (!string.IsNullOrWhiteSpace(line)) lastError = line.Trim(); };
            using var cancel = ct.Register(process.Kill);
            try
            {
                var stdin = process.StandardInput;
                byte[] bytes = new byte[0];
                foreach (var block in interleavedBlocks)
                {
                    ct.ThrowIfCancellationRequested();
                    if (bytes.Length < block.Length * 4) bytes = new byte[block.Length * 4];
                    var span = block.Span;
                    for (int i = 0; i < span.Length; i++)
                        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4, 4), Math.Clamp(span[i], -1f, 1f));
                    stdin.Write(bytes, 0, span.Length * 4);
                }
                stdin.Flush();
            }
            catch (IOException) { /* ffmpeg gave up early; its exit code and message explain why */ }
            finally
            {
                try { process.StandardInput.Dispose(); } catch (IOException) { }
            }
            process.StandardOutput.CopyTo(Stream.Null);
            int exit = process.WaitForExitAsync(ct).GetAwaiter().GetResult();
            ct.ThrowIfCancellationRequested();
            if (exit != 0)
                throw new AudioEncodeException($"could not encode {name}: {(lastError.Length > 0 ? lastError : DiagnoseMissingEncoder(ffmpeg, ct))}");
            File.Move(temp, destPath, overwrite: true);
        }
        finally
        {
            try { File.Delete(temp); } catch (IOException) { }
        }
    }

    private string DiagnoseMissingEncoder(string ffmpeg, CancellationToken ct)
    {
        try
        {
            var result = _runner.RunAsync(new ProcessSpec(ffmpeg, new[] { "-hide_banner", "-encoders" }), ct).GetAwaiter().GetResult();
            if (result.ExitCode == 0 && !result.StandardOutput.Contains("libmp3lame", StringComparison.Ordinal))
                return "this ffmpeg build has no MP3 encoder (libmp3lame)";
        }
        catch (Exception) when (!ct.IsCancellationRequested) { }
        return "ffmpeg exited with an error";
    }

    private static IEnumerable<ReadOnlyMemory<float>> InterleavedBlocks(AudioBuffer wav)
    {
        const int block = 1 << 16;
        int channels = wav.Channels;
        var scratch = new float[block * channels];
        for (long start = 0; start < wav.Length; start += block)
        {
            int n = (int)Math.Min(block, wav.Length - start);
            for (int c = 0; c < channels; c++)
            {
                var source = wav.Channel(c).Slice((int)start, n);
                for (int i = 0; i < n; i++) scratch[i * channels + c] = source[i];
            }
            yield return scratch.AsMemory(0, n * channels);
        }
    }
}
