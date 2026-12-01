using System.Buffers.Binary;
using System.Globalization;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Audio;

/// <summary>Turns an audio file into float32 [2, N] at 44.1 kHz.</summary>
public interface IAudioDecoder
{
    /// <summary>
    /// Decodes any readable file to planar stereo float32 at 44.1 kHz. Mono input is copied to both channels,
    /// anything with more than two channels is downmixed, and video, subtitle and data streams are ignored.
    /// </summary>
    /// <exception cref="FileNotFoundException">The path does not exist.</exception>
    /// <exception cref="FfmpegNotFoundException">ffmpeg is not installed.</exception>
    /// <exception cref="AudioDecodeException">The file holds no readable audio.</exception>
    AudioBuffer Decode(string path, CancellationToken ct = default);
}

/// <summary>
/// Decodes with the user's <c>ffmpeg</c>, run as a separate program, with the exact arguments of
/// <c>audio.py::decode</c> so a track started by the web version can be resumed here and every chunk lines up
/// (<c>library-format.md</c>, Decode).
/// </summary>
public sealed class FfmpegDecoder : IAudioDecoder
{
    /// <summary>Sample rate every decode is resampled to.</summary>
    public const int SampleRate = 44100;

    private const int ReadBytes = 1 << 20;
    private const int BlockFrames = 1 << 18;

    private readonly IToolLocator _tools;
    private readonly IProcessRunner _runner;

    /// <summary>Builds a decoder over the located tools.</summary>
    public FfmpegDecoder(IToolLocator tools, IProcessRunner runner)
    {
        _tools = tools;
        _runner = runner;
    }

    /// <summary>
    /// The channel layout arguments for an input with this many channels: an explicit pan for mono (a plain upmix
    /// would lower the level by 3 dB), otherwise a downmix to two channels.
    /// </summary>
    public static IReadOnlyList<string> LayoutArguments(int inputChannels) =>
        inputChannels == 1 ? new[] { "-af", "pan=stereo|c0=c0|c1=c0" } : new[] { "-ac", "2" };

    /// <summary>The full <c>ffmpeg</c> argument list for a file whose first audio stream has this many channels.</summary>
    public static IReadOnlyList<string> DecodeArguments(string path, int inputChannels)
    {
        var args = new List<string> { "-nostdin", "-v", "error", "-i", path, "-map", "0:a:0", "-vn", "-sn", "-dn" };
        args.AddRange(LayoutArguments(inputChannels));
        args.AddRange(new[] { "-f", "f32le", "-acodec", "pcm_f32le", "-ar", SampleRate.ToString(CultureInfo.InvariantCulture), "-" });
        return args;
    }

    /// <inheritdoc />
    public AudioBuffer Decode(string path, CancellationToken ct = default)
    {
        if (!File.Exists(path)) throw new FileNotFoundException($"file not found: {path}", path);
        var paths = FfmpegTools.Resolve(_tools);
        var name = Path.GetFileName(path);
        int inputChannels = ProbeChannels(paths.FFprobe, path, name, ct);
        var args = DecodeArguments(path, inputChannels);

        using var process = _runner.Start(new ProcessSpec(paths.FFmpeg, args));
        string lastError = "";
        process.ErrorLine += line => { if (!string.IsNullOrWhiteSpace(line)) lastError = line.Trim(); };
        using var cancel = ct.Register(process.Kill);
        try { process.StandardInput.Dispose(); } catch (IOException) { /* ffmpeg ran with -nostdin and may be gone already */ }

        var planar = new PlanarAccumulator();
        var buffer = new byte[ReadBytes];
        int carry = 0;
        var stdout = process.StandardOutput;
        while (true)
        {
            int read = stdout.Read(buffer, carry, buffer.Length - carry);
            if (read == 0) break;
            int have = carry + read;
            int whole = have - have % 8;
            planar.Add(buffer.AsSpan(0, whole));
            carry = have - whole;
            if (carry > 0) buffer.AsSpan(whole, carry).CopyTo(buffer);
        }
        int exit = process.WaitForExitAsync(ct).GetAwaiter().GetResult();
        ct.ThrowIfCancellationRequested();

        if (exit != 0)
        {
            string reason = string.IsNullOrEmpty(lastError) ? Diagnose(paths.FFmpeg, path, ct) : lastError;
            throw new AudioDecodeException($"could not decode {name}: {reason}");
        }
        if (planar.Frames == 0) throw new AudioDecodeException($"could not decode {name}: no audio in file");
        return planar.ToBuffer(name);
    }

    private int ProbeChannels(string ffprobe, string path, string name, CancellationToken ct)
    {
        var spec = new ProcessSpec(ffprobe, new[]
        {
            "-v", "error", "-select_streams", "a:0", "-show_entries", "stream=channels", "-of", "csv=p=0", path,
        });
        var result = _runner.RunAsync(spec, ct).GetAwaiter().GetResult();
        if (result.ExitCode != 0)
            throw new AudioDecodeException($"could not decode {name}: {FfmpegTools.LastLine(result.StandardError)}");
        var text = result.StandardOutput.Trim().Split(',')[0].Trim();
        if (text.Length == 0) throw new AudioDecodeException($"could not decode {name}: no audio stream in file");
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int channels))
            throw new AudioDecodeException($"could not decode {name}: unexpected ffprobe output '{text}'");
        return channels;
    }

    /// <summary>
    /// ffmpeg failed and the error line was not captured (the stderr reader starts when the process does, so a very
    /// early message can slip past a late subscriber). Run the same input to a null output to read the message.
    /// </summary>
    private string Diagnose(string ffmpeg, string path, CancellationToken ct)
    {
        try
        {
            var spec = new ProcessSpec(ffmpeg, new[] { "-nostdin", "-v", "error", "-i", path, "-map", "0:a:0", "-f", "null", "-" });
            var result = _runner.RunAsync(spec, ct).GetAwaiter().GetResult();
            var line = FfmpegTools.LastLine(result.StandardError);
            return line == "no error output" ? $"ffmpeg exited with an error" : line;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return "ffmpeg exited with an error";
        }
    }

    /// <summary>Collects interleaved float32 frames as planar blocks, then joins them into one buffer.</summary>
    private sealed class PlanarAccumulator
    {
        private readonly List<float[]> _left = new();
        private readonly List<float[]> _right = new();
        private int _fill = BlockFrames; // frames used in the last block; starts full so the first Add allocates

        public long Frames { get; private set; }

        public void Add(ReadOnlySpan<byte> interleaved)
        {
            int frames = interleaved.Length / 8;
            int at = 0;
            while (at < frames)
            {
                if (_fill == BlockFrames)
                {
                    _left.Add(new float[BlockFrames]);
                    _right.Add(new float[BlockFrames]);
                    _fill = 0;
                }
                int take = Math.Min(frames - at, BlockFrames - _fill);
                var l = _left[^1];
                var r = _right[^1];
                for (int i = 0; i < take; i++)
                {
                    int o = (at + i) * 8;
                    l[_fill + i] = BinaryPrimitives.ReadSingleLittleEndian(interleaved.Slice(o, 4));
                    r[_fill + i] = BinaryPrimitives.ReadSingleLittleEndian(interleaved.Slice(o + 4, 4));
                }
                _fill += take;
                at += take;
                Frames += take;
            }
        }

        public AudioBuffer ToBuffer(string name)
        {
            if (Frames * 2 > Array.MaxLength) throw new AudioDecodeException($"could not decode {name}: the file is too long");
            var data = new float[Frames * 2];
            CopyChannel(_left, data.AsSpan(0, (int)Frames));
            CopyChannel(_right, data.AsSpan((int)Frames, (int)Frames));
            return new AudioBuffer(data, 2, Frames);
        }

        private void CopyChannel(List<float[]> blocks, Span<float> dest)
        {
            int at = 0;
            for (int b = 0; b < blocks.Count; b++)
            {
                int n = b == blocks.Count - 1 ? _fill : BlockFrames;
                blocks[b].AsSpan(0, n).CopyTo(dest[at..]);
                at += n;
            }
        }
    }
}
