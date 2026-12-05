using System.Text;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Localization;
using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Audio;

/// <summary>
/// The built-in decoder on every OS, over the <c>sa_decode_*</c> functions of <c>libstemaudio</c>: AudioToolbox on macOS,
/// Media Foundation on Windows, miniaudio's WAV, FLAC and MP3 decoders on Linux. The library is the one that already
/// carries playback, so there is no second native file to build or ship.
/// </summary>
public sealed class ShimPlatformDecoder : IPlatformDecoder
{
    private const int ErrorBytes = 256;
    private const int TagBytes = 512;
    private const int ReadFrames = 1 << 15;

    private readonly PlatformKind _os;
    private readonly Capability _available;

    /// <summary>Loads the shim and checks that it matches this assembly.</summary>
    public ShimPlatformDecoder(PlatformKind os) : this(os, () => StemAudioNative.sa_abi_version()) { }

    internal ShimPlatformDecoder(PlatformKind os, Func<int> abiProbe)
    {
        _os = os;
        _available = Probe(abiProbe);
    }

    private static Capability Probe(Func<int> abiProbe)
    {
        var library = MiniAudioEngine.Probe(abiProbe);
        if (!library.Supported) return library;
        try
        {
            return StemAudioNative.sa_decode_available() == 1
                ? Capability.Yes
                : Capability.No(CoreText.Get("Decoder.NoBuiltIn"));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return Capability.No(MiniAudioEngine.NotBuiltReason);
        }
    }

    /// <inheritdoc />
    public Capability Availability => _available;

    /// <inheritdoc />
    public string Formats => CoreText.Get(_os switch
    {
        PlatformKind.MacOS => "Decoder.Formats.Mac",
        PlatformKind.Windows => "Decoder.Formats.Windows",
        _ => "Decoder.Formats.Linux",
    });

    /// <inheritdoc />
    public IReadOnlySet<string> Extensions => _os switch
    {
        PlatformKind.MacOS => MacExtensions,
        PlatformKind.Windows => WindowsExtensions,
        _ => LinuxExtensions,
    };

    private static readonly HashSet<string> MacExtensions = [".mp3", ".m4a", ".m4b", ".mp4", ".aac", ".alac", ".wav", ".wave", ".aif", ".aiff", ".aifc", ".caf", ".flac"];
    private static readonly HashSet<string> WindowsExtensions = [".mp3", ".m4a", ".m4b", ".mp4", ".aac", ".wav", ".wave", ".flac", ".wma"];
    private static readonly HashSet<string> LinuxExtensions = [".mp3", ".wav", ".wave", ".flac"];

    /// <inheritdoc />
    public IPcmReader Open(string path)
    {
        if (!_available.Supported) throw new AudioDecodeException(_available.Reason ?? CoreText.Get("Decoder.NoBuiltIn"));
        var error = new byte[ErrorBytes];
        int status = StemAudioNative.sa_decode_open(path, out int rate, out int channels, out _, out IntPtr handle, error, error.Length);
        if (status != StemAudioNative.Ok) throw new AudioDecodeException(ErrorText(error, status));
        IPcmReader reader = new Reader(handle, rate, channels);
        // Media Foundation returns the encoder's priming and padding; the other two decoders already trim them.
        if (_os == PlatformKind.Windows && TrimFor(path, rate) is { } trim && trim != Trim.None) reader = new TrimmedPcmReader(reader, trim);
        return reader;
    }

    private static Trim? TrimFor(string path, int rate) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp3" => GaplessInfo.Mp3(path),
        ".m4a" or ".m4b" or ".mp4" => GaplessInfo.M4a(path, rate),
        _ => null,
    };

    /// <inheritdoc />
    public TrackTags ReadTags(string path)
    {
        if (!_available.Supported) return TrackTags.Empty;
        try
        {
            if (_os == PlatformKind.Linux) return EmbeddedTags.Read(path);
            var title = new byte[TagBytes];
            var artist = new byte[TagBytes];
            var fromOs = StemAudioNative.sa_decode_tags(path, title, title.Length, artist, artist.Length) != StemAudioNative.Ok
                ? TrackTags.Empty
                : new TrackTags(Clean(Text(title)), Clean(Text(artist)));
            if (fromOs.Title is not null && fromOs.Artist is not null) return fromOs;
            // The OS reader leaves out what it does not know (Media Foundation reads no WAV INFO chunk): fill the gaps.
            var embedded = EmbeddedTags.Read(path);
            return new TrackTags(fromOs.Title ?? embedded.Title, fromOs.Artist ?? embedded.Artist);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return TrackTags.Empty;
        }
    }

    private static string? Clean(string text) => text.Trim() is { Length: > 0 } t ? t : null;

    private static string Text(byte[] buffer)
    {
        int end = Array.IndexOf(buffer, (byte)0);
        return Encoding.UTF8.GetString(buffer, 0, end < 0 ? buffer.Length : end);
    }

    private static string ErrorText(byte[] error, int status)
    {
        var text = Text(error);
        return text.Length > 0 ? text : CoreText.Format("Decoder.Failed", status);
    }

    private sealed class Reader : IPcmReader
    {
        private IntPtr _handle;

        public Reader(IntPtr handle, int rate, int channels)
        {
            _handle = handle;
            SampleRate = rate;
            Channels = channels;
        }

        public int SampleRate { get; }

        public int Channels { get; }

        public int Read(Span<float> interleaved)
        {
            if (_handle == IntPtr.Zero) throw new ObjectDisposedException(nameof(Reader));
            int frames = Math.Min(interleaved.Length / Channels, ReadFrames);
            if (frames <= 0) return 0;
            var error = new byte[ErrorBytes];
            int got = StemAudioNative.sa_decode_read(_handle, ref System.Runtime.InteropServices.MemoryMarshal.GetReference(interleaved), frames, error, error.Length);
            if (got < 0) throw new AudioDecodeException(ErrorText(error, got));
            return got;
        }

        public void Dispose()
        {
            var handle = _handle;
            _handle = IntPtr.Zero;
            if (handle != IntPtr.Zero) StemAudioNative.sa_decode_close(handle);
        }
    }
}
