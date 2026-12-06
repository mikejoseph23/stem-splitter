using System.Runtime.InteropServices;
using System.Text;
using StemSplitter.Core.Localization;
using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Audio;

/// <summary>
/// The M4A encoder on every OS, over the <c>sa_encode_*</c> functions of <c>libstemaudio</c>: AudioToolbox on macOS (256
/// kbps AAC), Media Foundation on Windows (192 kbps, the most its AAC encoder writes). Linux has no OS encoder, and the
/// capability says so.
/// </summary>
public sealed class ShimPlatformEncoder : IPlatformEncoder
{
    private const int ErrorBytes = 256;
    private const int BlockFrames = 1 << 14;

    private readonly PlatformKind _os;
    private readonly Capability _m4a;

    /// <summary>Loads the shim and checks that it matches this assembly and that the OS has an AAC encoder.</summary>
    public ShimPlatformEncoder(PlatformKind os) : this(os, () => StemAudioNative.sa_abi_version(), () => StemAudioNative.sa_encode_available()) { }

    internal ShimPlatformEncoder(PlatformKind os, Func<int> abiProbe, Func<int> encoderProbe)
    {
        _os = os;
        _m4a = Probe(os, abiProbe, encoderProbe);
    }

    private static Capability Probe(PlatformKind os, Func<int> abiProbe, Func<int> encoderProbe)
    {
        if (os == PlatformKind.Linux) return Capability.No(CoreText.Get("Encoder.NoM4a.Linux"));
        var library = MiniAudioEngine.Probe(abiProbe);
        if (!library.Supported) return library;
        try
        {
            return encoderProbe() == 1 ? Capability.Yes : Capability.No(CoreText.Get("Encoder.NoM4a"));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return Capability.No(MiniAudioEngine.NotBuiltReason);
        }
    }

    /// <inheritdoc />
    public Capability M4a => _m4a;

    /// <inheritdoc />
    public int M4aBitsPerSecond => _os == PlatformKind.Windows ? 192_000 : 256_000;

    /// <inheritdoc />
    public void EncodeM4a(IEnumerable<ReadOnlyMemory<float>> interleavedBlocks, int channels, int sampleRate, string destPath, CancellationToken ct = default)
    {
        if (!_m4a.Supported) throw new NotSupportedException(_m4a.Reason);
        // The temporary name keeps the .m4a extension: Media Foundation picks the container from it as well as from the attribute.
        var temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destPath))!, "." + Guid.NewGuid().ToString("N")[..8] + ".partial.m4a");
        var error = new byte[ErrorBytes];
        int status = StemAudioNative.sa_encode_m4a_open(temp, sampleRate, channels, M4aBitsPerSecond, out IntPtr handle, error, error.Length);
        if (status != StemAudioNative.Ok) throw new IOException(ErrorText(error, status));
        bool finished = false;
        try
        {
            foreach (var block in interleavedBlocks)
            {
                ct.ThrowIfCancellationRequested();
                var samples = block.Span;
                for (int offset = 0; offset < samples.Length; offset += BlockFrames * channels)
                {
                    var part = samples.Slice(offset, Math.Min(BlockFrames * channels, samples.Length - offset));
                    int frames = part.Length / channels;
                    if (frames == 0) continue;
                    status = StemAudioNative.sa_encode_write(handle, ref MemoryMarshal.GetReference(part), frames, error, error.Length);
                    if (status != StemAudioNative.Ok) throw new IOException(ErrorText(error, status));
                }
            }
            finished = true;
            var h = handle;
            handle = IntPtr.Zero;
            status = StemAudioNative.sa_encode_finish(h, error, error.Length);
            if (status != StemAudioNative.Ok) throw new IOException(ErrorText(error, status));
            File.Move(temp, destPath, overwrite: true);
        }
        finally
        {
            if (!finished && handle != IntPtr.Zero) StemAudioNative.sa_encode_discard(handle);
            try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static string ErrorText(byte[] error, int status)
    {
        int end = Array.IndexOf(error, (byte)0);
        var text = Encoding.UTF8.GetString(error, 0, end < 0 ? error.Length : end);
        return text.Length > 0 ? CoreText.Format("Encoder.Failed", text) : CoreText.Format("Encoder.FailedCode", status);
    }
}
