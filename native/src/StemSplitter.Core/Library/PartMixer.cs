using System.Buffers.Binary;

namespace StemSplitter.Core.Library;

/// <summary>One thing that sounds: a split part or an added part.</summary>
/// <param name="Key"><c>stem:&lt;name&gt;</c> or <c>part:&lt;id&gt;</c>, as a saved version names it.</param>
/// <param name="Start">Song position of its first sample.</param>
/// <param name="Length">Samples per channel.</param>
/// <param name="Read">Fills a buffer with interleaved left and right samples from an index of its own on.</param>
public sealed record MixInput(string Key, long Start, long Length, Action<long, Span<short>> Read);

/// <summary>
/// The mixing rules of <c>docs/library-format.md</c>, "Mixing": every part at its own position, one gain each, added in
/// order, not clipped. The reference mixes in <c>native/golden/library-v3</c> check it. Exporting one mixed file uses it; the player does not.
/// </summary>
public static class PartMixer
{
    /// <summary>This level and anything below it is silence.</summary>
    public const double SilenceDb = -60;

    /// <summary>The highest level.</summary>
    public const double MaxDb = 6;

    /// <summary>The song's inputs in mixing order: the split parts, then the added parts. Chunks not ready are silent.</summary>
    public static IReadOnlyList<MixInput> InputsOf(Song song, string folder)
    {
        var inputs = new List<MixInput>();
        if (song.Split is { } split) inputs.AddRange(StemsOf(split, folder));
        foreach (var part in song.Parts)
        {
            string wav = Path.Combine(folder, LibraryFormat.PartsFolder, part.Id + ".wav");
            long data = PartWav.Find(wav)?.Offset ?? throw new FileNotFoundException("the part's audio is gone", wav);
            inputs.Add(new MixInput("part:" + part.Id, part.Start, part.Frames, (at, dest) => ReadSamples(wav, data + at * 4, dest)));
        }
        return inputs;
    }

    /// <summary>The split parts alone, in <c>sources</c> order. Chunks not ready are silent.</summary>
    public static IReadOnlyList<MixInput> StemsOf(TrackInfo split, string folder)
    {
        string stems = Path.Combine(folder, LibraryFormat.StemsFile);
        return split.Sources.Select((name, stem) =>
            new MixInput("stem:" + name, 0, split.NumSamples, (at, dest) => ReadStem(stems, split, stem, at, dest))).ToList();
    }

    /// <summary>One gain per input. Without a saved version, or for a part it does not name: 1.</summary>
    public static IReadOnlyList<double> GainsFor(IReadOnlyList<MixInput> inputs, SongMix? mix) =>
        inputs.Select(i => mix is not null && mix.Levels.TryGetValue(i.Key, out var level) ? level.Gain : 1.0).ToList();

    /// <summary>Mixes from song position <paramref name="start"/> into <paramref name="left"/> and <paramref name="right"/> (same length).</summary>
    public static void Mix(IReadOnlyList<MixInput> inputs, IReadOnlyList<double> gains, long start, Span<float> left, Span<float> right)
    {
        left.Clear();
        right.Clear();
        for (int k = 0; k < inputs.Count; k++)
        {
            var input = inputs[k];
            float gain = (float)gains[k];
            long from = Math.Max(start, input.Start), to = Math.Min(start + left.Length, input.Start + input.Length);
            if (gain == 0 || from >= to) continue;
            var samples = new short[(to - from) * 2];
            input.Read(from - input.Start, samples);
            int offset = (int)(from - start);
            for (int i = 0; i < samples.Length / 2; i++)
            {
                left[offset + i] += Int16Pcm.ToFloat(samples[i * 2]) * gain;
                right[offset + i] += Int16Pcm.ToFloat(samples[i * 2 + 1]) * gain;
            }
        }
    }

    private static void ReadStem(string path, TrackInfo split, int stem, long at, Span<short> dest)
    {
        int n = dest.Length / 2;
        var run = new short[n];
        for (int c = 0; c < 2; c++)
        {
            ReadSamples(path, (((long)stem * split.Channels + Math.Min(c, split.Channels - 1)) * split.NumSamples + at) * 2, run);
            for (int i = 0; i < n; i++) dest[i * 2 + c] = split.ChunksReady[(int)((at + i) / split.ChunkSamples)] ? run[i] : (short)0;
        }
    }

    private static void ReadSamples(string path, long offset, Span<short> dest)
    {
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[dest.Length * 2];
        for (int got = 0; got < bytes.Length;)
        {
            int read = RandomAccess.Read(file, bytes.AsSpan(got), offset + got);
            if (read == 0) throw new EndOfStreamException($"{path} is shorter than expected");
            got += read;
        }
        for (int i = 0; i < dest.Length; i++) dest[i] = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(i * 2, 2));
    }
}

/// <summary>Finds the samples in an added part's WAV file, whoever wrote it ("The WAV file" in <c>docs/library-format.md</c>).</summary>
internal static class PartWav
{
    /// <summary>Where the samples start and how many there are per channel, or null when the part is not usable.</summary>
    public static (long Offset, long Frames)? Find(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> head = stackalloc byte[12];
            if (file.ReadAtLeast(head, 12, false) < 12 || !head[..4].SequenceEqual("RIFF"u8) || !head[8..].SequenceEqual("WAVE"u8)) return null;
            bool formatFits = false;
            Span<byte> format = stackalloc byte[40];
            while (file.ReadAtLeast(head[..8], 8, false) == 8)
            {
                long size = BinaryPrimitives.ReadUInt32LittleEndian(head[4..]), body = file.Position;
                if (head[..4].SequenceEqual("fmt "u8))
                {
                    if (size is not (16 or 18 or 40) || file.ReadAtLeast(format[..(int)size], (int)size, false) < size) return null;
                    ushort tag = BinaryPrimitives.ReadUInt16LittleEndian(format);
                    bool pcm = tag == 1 || tag == 0xFFFE && size == 40 && format[24] == 1 && format[25] == 0;
                    formatFits = pcm && BinaryPrimitives.ReadUInt16LittleEndian(format[2..]) == 2
                        && BinaryPrimitives.ReadUInt32LittleEndian(format[4..]) == 44100
                        && BinaryPrimitives.ReadUInt16LittleEndian(format[14..]) == 16;
                }
                else if (head[..4].SequenceEqual("data"u8))
                {
                    long frames = Math.Min(size, file.Length - body) / 4;
                    return formatFits && frames > 0 ? (body, frames) : null;
                }
                file.Position = body + size + size % 2;
            }
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
