namespace StemSplitter.Core.Platform;

/// <summary>
/// The operating system's own AAC encoder, for exporting stems as M4A: AudioToolbox on macOS, Media Foundation on Windows.
/// Linux has none, and says so (<see cref="M4a"/>), so the app offers WAV there.
/// </summary>
public interface IPlatformEncoder
{
    /// <summary>Whether M4A (AAC) files can be written here; otherwise one sentence a user can read.</summary>
    Capability M4a { get; }

    /// <summary>The AAC bitrate written, in bits per second (for the export sheet's size estimate).</summary>
    int M4aBitsPerSecond { get; }

    /// <summary>
    /// Encodes interleaved float32 blocks (L R L R ... for stereo) to an M4A file, replacing any file already there. The
    /// file is written under a temporary name and renamed when the encoder finishes, so a failure never leaves a partial file.
    /// </summary>
    /// <exception cref="NotSupportedException">M4A cannot be written here (<see cref="M4a"/>).</exception>
    /// <exception cref="IOException">The encoder failed; the message says why.</exception>
    void EncodeM4a(IEnumerable<ReadOnlyMemory<float>> interleavedBlocks, int channels, int sampleRate, string destPath, CancellationToken ct = default);
}

/// <summary>An encoder for a machine that has none (Linux, a test host): M4A is refused with the reason.</summary>
public sealed class UnsupportedPlatformEncoder : IPlatformEncoder
{
    private readonly string _reason;

    /// <summary>Builds an encoder that refuses M4A with <paramref name="reason"/>.</summary>
    public UnsupportedPlatformEncoder(string reason) => _reason = reason;

    /// <inheritdoc />
    public Capability M4a => Capability.No(_reason);

    /// <inheritdoc />
    public int M4aBitsPerSecond => 0;

    /// <inheritdoc />
    public void EncodeM4a(IEnumerable<ReadOnlyMemory<float>> interleavedBlocks, int channels, int sampleRate, string destPath, CancellationToken ct = default) =>
        throw new NotSupportedException(_reason);
}
