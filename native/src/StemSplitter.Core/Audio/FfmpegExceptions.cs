namespace StemSplitter.Core.Audio;

/// <summary>Base class for decode and encode failures. The message is one sentence a user can read.</summary>
public class AudioException : Exception
{
    /// <summary>Builds the exception with a readable message.</summary>
    public AudioException(string message) : base(message) { }

    /// <summary>Builds the exception with a readable message and the underlying cause.</summary>
    public AudioException(string message, Exception? inner) : base(message, inner) { }
}

/// <summary><c>ffmpeg</c> or <c>ffprobe</c> is not installed. The message says how to install it.</summary>
public sealed class FfmpegNotFoundException : AudioException
{
    /// <summary>Builds the exception with the install guidance from <see cref="Platform.IToolLocator"/>.</summary>
    public FfmpegNotFoundException(string message) : base(message) { }
}

/// <summary>The file exists but <c>ffmpeg</c> could not read audio from it.</summary>
public sealed class AudioDecodeException : AudioException
{
    /// <summary>Builds the exception; the message reads <c>could not decode name.ext: reason</c>.</summary>
    public AudioDecodeException(string message) : base(message) { }

    /// <summary>Builds the exception with the decoder's own failure as its cause.</summary>
    public AudioDecodeException(string message, Exception? inner) : base(message, inner) { }
}

/// <summary><c>ffmpeg</c> could not write the output file.</summary>
public sealed class AudioEncodeException : AudioException
{
    /// <summary>Builds the exception; the message reads <c>could not encode name.ext: reason</c>.</summary>
    public AudioEncodeException(string message) : base(message) { }
}
