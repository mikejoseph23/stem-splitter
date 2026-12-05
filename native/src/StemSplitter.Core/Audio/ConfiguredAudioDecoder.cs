using StemSplitter.Core.Localization;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Audio;

/// <summary>
/// The app's decoder: picks between the built-in decoder and ffmpeg by the <c>decoder</c> setting, read at every decode so
/// a change applies to the next song at once.
/// </summary>
/// <remarks>
/// <para><b>Automatic</b> tries the built-in decoder, and only when it cannot open the file uses ffmpeg, if it is
/// installed. With no ffmpeg, a file whose format the built-in decoder is not documented to read raises
/// <see cref="FfmpegNotFoundException"/> (the app turns that into its ffmpeg guide); a file of a format it does read that
/// is damaged, or something that is not audio at all, keeps the decoder's own error.</para>
/// <para><b>Built-in</b> never starts ffmpeg. <b>ffmpeg</b> never uses the built-in decoder.</para>
/// <para>A caller that must keep earlier work aligned names the decoder with <c>require</c> (<see cref="IAudioDecoder.DecodeFor"/>):
/// that decoder runs whatever the setting says, because the setting is a preference and alignment is a fact.</para>
/// </remarks>
public sealed class ConfiguredAudioDecoder : IAudioDecoder
{
    private readonly Func<DecoderMode> _mode;
    private readonly BuiltInAudioDecoder _builtIn;
    private readonly IAudioDecoder _ffmpeg;
    private readonly IToolLocator _tools;
    private readonly IPlatformDecoder _platform;

    /// <summary>Builds the selector. <paramref name="mode"/> is asked at every decode.</summary>
    public ConfiguredAudioDecoder(Func<DecoderMode> mode, BuiltInAudioDecoder builtIn, IAudioDecoder ffmpeg, IToolLocator tools, IPlatformDecoder platform)
    {
        _mode = mode;
        _builtIn = builtIn;
        _ffmpeg = ffmpeg;
        _tools = tools;
        _platform = platform;
    }

    /// <inheritdoc />
    public AudioBuffer Decode(string path, CancellationToken ct = default) => DecodeFor(path, null, ct).Audio;

    /// <inheritdoc />
    public DecodeResult DecodeFor(string path, DecoderKind? require, CancellationToken ct = default)
    {
        if (!File.Exists(path)) throw new FileNotFoundException($"file not found: {path}", path);
        if (require == DecoderKind.Ffmpeg) return _ffmpeg.DecodeFor(path, DecoderKind.Ffmpeg, ct);
        if (require == DecoderKind.BuiltIn) return _builtIn.DecodeFor(path, DecoderKind.BuiltIn, ct);

        switch (_mode())
        {
            case DecoderMode.Ffmpeg:
                return _ffmpeg.DecodeFor(path, DecoderKind.Ffmpeg, ct);
            case DecoderMode.BuiltIn:
                return BuiltInOnly(path, ct);
            default:
                return Automatic(path, ct);
        }
    }

    private DecodeResult BuiltInOnly(string path, CancellationToken ct)
    {
        try { return _builtIn.DecodeFor(path, DecoderKind.BuiltIn, ct); }
        catch (AudioDecodeException ex) when (!ReadsFormat(path) && AudioFormats.IsKnownAudio(FileNames.Suffix(path)))
        {
            // The built-in decoder is not meant to read this format at all: say which setting would.
            throw new AudioDecodeException(CoreText.Format("Decoder.BuiltInCannot", AudioFormats.Label(path), _builtIn.Formats), ex);
        }
    }

    private DecodeResult Automatic(string path, CancellationToken ct)
    {
        AudioDecodeException? builtInError = null;
        try { return _builtIn.DecodeFor(path, DecoderKind.BuiltIn, ct); }
        catch (AudioDecodeException ex) { builtInError = ex; }

        if (_tools.FFmpeg.Path is not null) return _ffmpeg.DecodeFor(path, DecoderKind.Ffmpeg, ct);

        // No ffmpeg to fall back on. A format this OS reads that failed is a damaged file; anything that is not audio at
        // all is said as such. Only an audio format the built-in decoder does not read needs ffmpeg.
        string extension = FileNames.Suffix(path);
        if (ReadsFormat(path) || !AudioFormats.IsKnownAudio(extension)) throw builtInError;
        throw new FfmpegNotFoundException(CoreText.Format("Decoder.NeedsFfmpeg", AudioFormats.Label(path)));
    }

    private bool ReadsFormat(string path) => _platform.Availability.Supported && _platform.Extensions.Contains(FileNames.Suffix(path).ToLowerInvariant());
}
