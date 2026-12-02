using System.Buffers.Binary;

namespace StemSplitter.Core.Recording;

/// <summary>
/// Writes a 24-bit PCM WAV file a little at a time. The header is written first and corrected after every
/// <see cref="Write"/>, so the file is a complete, playable WAV at every moment: a crash leaves everything up to the last
/// write playable, never a file whose header says zero bytes or a size that is not there.
/// </summary>
/// <remarks>
/// The stream must be seekable. Samples are float in [-1, 1], clamped, scaled by 8388607 and rounded to nearest (halves
/// away from zero), the usual symmetric 24-bit conversion. A WAV size field is 32 bits, so a file holds at most
/// <see cref="MaxFrames"/> frames (about 4.2 hours of 44.1 kHz stereo); <see cref="Write"/> refuses to go past it.
/// </remarks>
public sealed class WavWriter : IDisposable
{
    /// <summary>Bytes before the first sample.</summary>
    public const int HeaderBytes = 44;

    /// <summary>Bytes per sample.</summary>
    public const int BytesPerSample = 3;

    /// <summary>Most frames a stereo 24-bit file can hold under the 32-bit size fields, leaving a little room for the header.</summary>
    public const long MaxFrames = (uint.MaxValue - 1024) / (2 * BytesPerSample);

    private const float Scale = 8388607f;

    private readonly Stream _stream;
    private readonly int _channels;
    private readonly bool _leaveOpen;
    private byte[] _scratch = new byte[4096 * 2 * BytesPerSample];
    private long _frames;
    private bool _disposed;

    /// <summary>Writes the header (a valid, empty WAV) and keeps the stream for the samples.</summary>
    /// <param name="stream">A seekable, writable stream positioned at its start.</param>
    /// <param name="sampleRate">Frames per second.</param>
    /// <param name="channels">Interleaved channels.</param>
    /// <param name="leaveOpen">True to leave the stream open on dispose.</param>
    public WavWriter(Stream stream, int sampleRate = 44100, int channels = 2, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek || !stream.CanWrite) throw new ArgumentException("A WAV file needs a stream that can seek and write.", nameof(stream));
        _stream = stream;
        _channels = channels;
        _leaveOpen = leaveOpen;
        SampleRate = sampleRate;
        WriteHeader();
        _stream.Flush();
    }

    /// <summary>Frames per second.</summary>
    public int SampleRate { get; }

    /// <summary>Frames written so far.</summary>
    public long Frames => _frames;

    /// <summary>The 24-bit value for a sample, as it lands in the file (-8388607 to 8388607).</summary>
    public static int ToInt24(float sample)
    {
        if (float.IsNaN(sample)) return 0;
        float clamped = Math.Clamp(sample, -1f, 1f);
        return (int)MathF.Round(clamped * Scale, MidpointRounding.AwayFromZero);
    }

    /// <summary>The float a 24-bit value reads back as.</summary>
    public static float FromInt24(int value) => value / Scale;

    /// <summary>
    /// Appends interleaved frames and corrects the header, so the file on disk is complete as of this call.
    /// </summary>
    /// <exception cref="IOException">The file could not be written (a full disk, for one). What was written before is still a valid file.</exception>
    /// <exception cref="InvalidOperationException">The file would pass the 4 GiB limit of the format.</exception>
    public void Write(ReadOnlySpan<float> interleaved)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (interleaved.Length % _channels != 0) throw new ArgumentException("Whole frames only.", nameof(interleaved));
        long frames = interleaved.Length / _channels;
        if (frames == 0) return;
        if (_frames + frames > MaxFrames) throw new InvalidOperationException("The file reached the size limit of the WAV format.");

        int needed = interleaved.Length * BytesPerSample;
        if (_scratch.Length < needed) _scratch = new byte[needed];
        for (int i = 0; i < interleaved.Length; i++)
        {
            int v = ToInt24(interleaved[i]);
            int at = i * BytesPerSample;
            _scratch[at] = (byte)v;
            _scratch[at + 1] = (byte)(v >> 8);
            _scratch[at + 2] = (byte)(v >> 16);
        }
        long good = HeaderBytes + _frames * _channels * BytesPerSample;
        try
        {
            _stream.Seek(good, SeekOrigin.Begin);
            _stream.Write(_scratch, 0, needed);
            _frames += frames;
            WriteHeader();
            _stream.Flush();
        }
        catch (IOException)
        {
            // A write that stopped half way (a full disk) leaves bytes the header does not count. Take them off again so the
            // file is exactly what the header says; if even that fails, readers still stop at the header's size.
            if (_frames * _channels * BytesPerSample + HeaderBytes != good) _frames = (good - HeaderBytes) / (_channels * BytesPerSample);
            try { _stream.SetLength(good); } catch (Exception ex) when (ex is IOException or NotSupportedException) { }
            throw;
        }
    }

    /// <summary>Corrects the header and closes the stream (unless it was left open). Safe to call twice.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            WriteHeader();
            _stream.Flush();
        }
        finally
        {
            if (!_leaveOpen) _stream.Dispose();
        }
    }

    private void WriteHeader()
    {
        Span<byte> h = stackalloc byte[HeaderBytes];
        long dataBytes = _frames * _channels * BytesPerSample;
        int blockAlign = _channels * BytesPerSample;
        "RIFF"u8.CopyTo(h);
        BinaryPrimitives.WriteUInt32LittleEndian(h[4..], (uint)(36 + dataBytes));
        "WAVE"u8.CopyTo(h[8..]);
        "fmt "u8.CopyTo(h[12..]);
        BinaryPrimitives.WriteUInt32LittleEndian(h[16..], 16);
        BinaryPrimitives.WriteUInt16LittleEndian(h[20..], 1);                       // PCM
        BinaryPrimitives.WriteUInt16LittleEndian(h[22..], (ushort)_channels);
        BinaryPrimitives.WriteUInt32LittleEndian(h[24..], (uint)SampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(h[28..], (uint)(SampleRate * blockAlign));
        BinaryPrimitives.WriteUInt16LittleEndian(h[32..], (ushort)blockAlign);
        BinaryPrimitives.WriteUInt16LittleEndian(h[34..], BytesPerSample * 8);
        "data"u8.CopyTo(h[36..]);
        BinaryPrimitives.WriteUInt32LittleEndian(h[40..], (uint)dataBytes);
        _stream.Seek(0, SeekOrigin.Begin);
        _stream.Write(h);
    }
}
