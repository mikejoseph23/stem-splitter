using System.Buffers.Binary;
using System.Text;

namespace StemSplitter.Core.Tests.Recording;

/// <summary>A strict reader for the WAV files the recorder writes: 24-bit PCM, 44.1 kHz, stereo, header consistent with the length.</summary>
internal sealed record WavFile(int Channels, int SampleRate, int Bits, int[] Samples)
{
    public long Frames => Samples.Length / Channels;

    /// <summary>Reads <paramref name="bytes"/>, failing the test when the header is not a complete, consistent WAV of exactly this length.</summary>
    public static WavFile Parse(byte[] bytes, string what = "file")
    {
        Assert.True(bytes.Length >= 44, $"{what}: shorter than a WAV header ({bytes.Length} bytes)");
        Assert.Equal("RIFF", Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(bytes, 8, 4));
        Assert.Equal("fmt ", Encoding.ASCII.GetString(bytes, 12, 4));
        Assert.Equal(16u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(16)));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(20)));
        int channels = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(22));
        int rate = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(24));
        int bits = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(34));
        int blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(32));
        Assert.Equal((uint)(rate * blockAlign), BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(28)));
        Assert.Equal(channels * bits / 8, blockAlign);
        Assert.Equal("data", Encoding.ASCII.GetString(bytes, 36, 4));
        uint dataBytes = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(40));
        Assert.Equal((uint)(bytes.Length - 44), dataBytes);
        Assert.Equal((uint)(bytes.Length - 8), BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)));
        Assert.Equal(0, dataBytes % blockAlign);

        Assert.Equal(24, bits);
        var samples = new int[dataBytes / 3];
        for (int i = 0; i < samples.Length; i++)
        {
            int at = 44 + i * 3;
            int v = bytes[at] | (bytes[at + 1] << 8) | (bytes[at + 2] << 16);
            samples[i] = (v << 8) >> 8;   // sign-extend 24 bits
        }
        return new WavFile(channels, rate, bits, samples);
    }

    /// <summary>Reads a file that may still be open for writing.</summary>
    public static WavFile Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return Parse(copy.ToArray(), Path.GetFileName(path));
    }

    /// <summary>The 24-bit values the writer makes of these floats.</summary>
    public static int[] Quantize(IEnumerable<float> samples) => samples.Select(StemSplitter.Core.Recording.WavWriter.ToInt24).ToArray();
}
