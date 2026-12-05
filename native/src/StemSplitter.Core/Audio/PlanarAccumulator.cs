using System.Buffers.Binary;

namespace StemSplitter.Core.Audio;

/// <summary>Collects interleaved float32 frames as planar blocks, then joins them into one buffer.</summary>
internal sealed class PlanarAccumulator
{
    private const int BlockFrames = 1 << 18;

    private readonly List<float[]> _left = new();
    private readonly List<float[]> _right = new();
    private int _fill = BlockFrames; // frames used in the last block; starts full so the first Add allocates

    public long Frames { get; private set; }

    /// <summary>Adds little-endian float32 stereo frames (8 bytes each); a trailing partial frame is ignored.</summary>
    public void Add(ReadOnlySpan<byte> interleaved) => AddFrames(interleaved.Length / 8, interleaved, default);

    /// <summary>Adds interleaved stereo float32 frames (two values each); a trailing odd value is ignored.</summary>
    public void Add(ReadOnlySpan<float> interleaved) => AddFrames(interleaved.Length / 2, default, interleaved);

    private void AddFrames(int frames, ReadOnlySpan<byte> bytes, ReadOnlySpan<float> floats)
    {
        int at = 0;
        while (at < frames)
        {
            if (_fill == BlockFrames)
            {
                _left.Add(new float[BlockFrames]);
                _right.Add(new float[BlockFrames]);
                _fill = 0;
            }
            int take = Math.Min(frames - at, BlockFrames - _fill);
            var l = _left[^1];
            var r = _right[^1];
            if (!bytes.IsEmpty)
            {
                for (int i = 0; i < take; i++)
                {
                    int o = (at + i) * 8;
                    l[_fill + i] = BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(o, 4));
                    r[_fill + i] = BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(o + 4, 4));
                }
            }
            else
            {
                for (int i = 0; i < take; i++)
                {
                    l[_fill + i] = floats[(at + i) * 2];
                    r[_fill + i] = floats[(at + i) * 2 + 1];
                }
            }
            _fill += take;
            at += take;
            Frames += take;
        }
    }

    public AudioBuffer ToBuffer(string name)
    {
        if (Frames * 2 > Array.MaxLength) throw new AudioDecodeException($"could not decode {name}: the file is too long");
        var data = new float[Frames * 2];
        CopyChannel(_left, data.AsSpan(0, (int)Frames));
        CopyChannel(_right, data.AsSpan((int)Frames, (int)Frames));
        return new AudioBuffer(data, 2, Frames);
    }

    private void CopyChannel(List<float[]> blocks, Span<float> dest)
    {
        int at = 0;
        for (int b = 0; b < blocks.Count; b++)
        {
            int n = b == blocks.Count - 1 ? _fill : BlockFrames;
            blocks[b].AsSpan(0, n).CopyTo(dest[at..]);
            at += n;
        }
    }
}
