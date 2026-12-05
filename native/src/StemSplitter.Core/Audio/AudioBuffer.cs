namespace StemSplitter.Core.Audio;

/// <summary>
/// Planar float32 audio: <see cref="Channels"/> channels of <see cref="Length"/> samples each, stored one channel after
/// the other. Sample rate is not carried; everything in the engine is 44.1 kHz.
/// </summary>
public sealed class AudioBuffer
{
    private readonly float[] _data;

    /// <summary>Wraps an existing planar array (no copy). Its length must be <c>channels * length</c>.</summary>
    public AudioBuffer(float[] data, int channels, long length)
    {
        if (channels <= 0) throw new ArgumentOutOfRangeException(nameof(channels));
        if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
        if (data.LongLength != channels * length)
            throw new ArgumentException("Data length must equal channels * length.", nameof(data));
        _data = data;
        Channels = channels;
        Length = length;
    }

    /// <summary>Allocates a zeroed buffer.</summary>
    public AudioBuffer(int channels, long length) : this(new float[checked(channels * length)], channels, length) { }

    /// <summary>Number of channels (2 for everything the engine handles).</summary>
    public int Channels { get; }

    /// <summary>Samples per channel.</summary>
    public long Length { get; }

    /// <summary>All samples, planar.</summary>
    public Span<float> Data => _data;

    /// <summary>One channel's samples.</summary>
    public Span<float> Channel(int index)
    {
        if ((uint)index >= (uint)Channels) throw new ArgumentOutOfRangeException(nameof(index));
        return _data.AsSpan(checked((int)(index * Length)), checked((int)Length));
    }

    /// <summary>A copy of the samples as interleaved frames (L, R, L, R, ...), as a capture stream delivers them.</summary>
    public float[] ToInterleaved()
    {
        var interleaved = new float[checked((int)(Length * Channels))];
        for (int c = 0; c < Channels; c++)
        {
            var channel = Channel(c);
            for (int i = 0; i < channel.Length; i++) interleaved[i * Channels + c] = channel[i];
        }
        return interleaved;
    }
}
