using StemSplitter.Core.Audio;

namespace StemSplitter.Core.Platform;

/// <summary>
/// The operating system's own audio decoder, behind the app's built-in decoding (the <c>decoder</c> setting). macOS
/// uses AudioToolbox, Windows uses Media Foundation, Linux uses the WAV, FLAC and MP3 decoders of the audio shim. It
/// hands over the file's samples at its own rate; <see cref="BuiltInAudioDecoder"/> turns them into the 44.1 kHz stereo
/// every other part of the app expects.
/// </summary>
public interface IPlatformDecoder
{
    /// <summary>Whether this machine can decode at all; otherwise one sentence a user can read.</summary>
    Capability Availability { get; }

    /// <summary>The formats this operating system reads, as a short phrase for the doctor (<c>MP3, AAC and M4A, WAV</c>).</summary>
    string Formats { get; }

    /// <summary>The file extensions (lower-case, with the dot) this operating system is documented to read.</summary>
    IReadOnlySet<string> Extensions { get; }

    /// <summary>Opens a file for reading.</summary>
    /// <exception cref="AudioDecodeException">The operating system cannot open or read the file.</exception>
    IPcmReader Open(string path);

    /// <summary>The title and artist tags of a file; <see cref="TrackTags.Empty"/> when there are none. Never throws.</summary>
    TrackTags ReadTags(string path);
}

/// <summary>An open file being decoded to float32. One or two channels, at the file's own sample rate.</summary>
public interface IPcmReader : IDisposable
{
    /// <summary>The file's sample rate in Hz.</summary>
    int SampleRate { get; }

    /// <summary>1 or 2.</summary>
    int Channels { get; }

    /// <summary>Fills <paramref name="interleaved"/> with whole frames; returns how many frames it wrote, 0 at the end.</summary>
    /// <exception cref="AudioDecodeException">The file could not be read to its end.</exception>
    int Read(Span<float> interleaved);
}

/// <summary>A platform decoder for a machine that has none (a stub, a test host): every file is refused with the reason.</summary>
public sealed class UnsupportedPlatformDecoder : IPlatformDecoder
{
    private readonly string _reason;

    /// <summary>Builds a decoder that refuses everything with <paramref name="reason"/>.</summary>
    public UnsupportedPlatformDecoder(string reason) => _reason = reason;

    /// <inheritdoc />
    public Capability Availability => Capability.No(_reason);

    /// <inheritdoc />
    public string Formats => "";

    /// <inheritdoc />
    public IReadOnlySet<string> Extensions { get; } = new HashSet<string>();

    /// <inheritdoc />
    public IPcmReader Open(string path) => throw new AudioDecodeException(_reason);

    /// <inheritdoc />
    public TrackTags ReadTags(string path) => TrackTags.Empty;
}
