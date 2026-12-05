using StemSplitter.Core.Dsp;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Audio;

/// <summary>
/// Decodes with the operating system's own decoder (<see cref="IPlatformDecoder"/>) and brings the result to what the rest
/// of the app expects, the same as the ffmpeg path: planar stereo float32 at 44.1 kHz. A mono file is copied to both
/// sides (not lowered by 3 dB), and a file at another rate goes through <see cref="Resampler"/>, the converter the live
/// pipeline uses, so every OS resamples with the same code. A file at 44.1 kHz is not touched.
/// </summary>
public sealed class BuiltInAudioDecoder : IAudioDecoder
{
    /// <summary>Sample rate every decode ends at.</summary>
    public const int SampleRate = FfmpegDecoder.SampleRate;

    private const int ReadFrames = 1 << 15;

    private readonly IPlatformDecoder _platform;

    /// <summary>Builds a decoder over the OS decoder.</summary>
    public BuiltInAudioDecoder(IPlatformDecoder platform) => _platform = platform;

    /// <summary>Whether this machine has a built-in decoder.</summary>
    public Capability Availability => _platform.Availability;

    /// <summary>The formats it reads, for display.</summary>
    public string Formats => _platform.Formats;

    /// <inheritdoc />
    public DecodeResult DecodeFor(string path, DecoderKind? require, CancellationToken ct = default) =>
        require == DecoderKind.Ffmpeg
            ? throw new InvalidOperationException("The built-in decoder does not decode with ffmpeg.")
            : new DecodeResult(Decode(path, ct), DecoderKind.BuiltIn);

    /// <inheritdoc />
    /// <exception cref="AudioDecodeException">There is no built-in decoder here, or it cannot read the file.</exception>
    public AudioBuffer Decode(string path, CancellationToken ct = default)
    {
        if (!File.Exists(path)) throw new FileNotFoundException($"file not found: {path}", path);
        var name = Path.GetFileName(path);
        var capability = _platform.Availability;
        if (!capability.Supported) throw new AudioDecodeException($"could not decode {name}: {capability.Reason}");

        try
        {
            using var reader = _platform.Open(path);
            if (reader.Channels is < 1 or > 2 || reader.SampleRate < 1)
                throw new AudioDecodeException($"could not decode {name}: {Localization.CoreText.Format("Decoder.UnsupportedLayout", reader.Channels)}");

            var resampler = reader.SampleRate == SampleRate ? null : new Resampler(reader.SampleRate, SampleRate, 2);
            var planar = new PlanarAccumulator();
            var input = new float[ReadFrames * reader.Channels];
            var stereo = new float[ReadFrames * 2];
            var resampled = new float[resampler is null ? 0 : Math.Max(stereo.Length, 8192)];

            void Emit(ReadOnlySpan<float> frames)
            {
                if (resampler is null) { planar.Add(frames); return; }
                resampler.Write(frames);
                DrainTo(resampler, resampled, planar);
            }

            while (true)
            {
                ct.ThrowIfCancellationRequested();
                int frames = reader.Read(input);
                if (frames <= 0) break;
                if (reader.Channels == 2) Emit(input.AsSpan(0, frames * 2));
                else
                {
                    for (int i = 0; i < frames; i++) { stereo[2 * i] = input[i]; stereo[2 * i + 1] = input[i]; }
                    Emit(stereo.AsSpan(0, frames * 2));
                }
            }
            if (resampler is not null)
            {
                resampler.Complete();
                DrainTo(resampler, resampled, planar);
            }
            if (planar.Frames == 0) throw new AudioDecodeException($"could not decode {name}: no audio in file");
            return planar.ToBuffer(name);
        }
        catch (AudioDecodeException ex) when (!ex.Message.StartsWith("could not decode ", StringComparison.Ordinal))
        {
            throw new AudioDecodeException($"could not decode {name}: {ex.Message}", ex);
        }
    }

    private static void DrainTo(Resampler resampler, float[] scratch, PlanarAccumulator planar)
    {
        while (true)
        {
            int got = resampler.Read(scratch);
            if (got <= 0) break;
            planar.Add(scratch.AsSpan(0, got * 2));
        }
    }
}
