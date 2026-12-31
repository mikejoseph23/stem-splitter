using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;
using StemSplitter.Core.Audio;

namespace StemSplitter.Core.Library;

public sealed partial class StemLibrary
{
    // stems.i16 is raw int16 little-endian, planar: sample i of source s, channel c is at byte
    // ((s * channels + c) * N + i) * 2. A chunk is S * channels separate runs.

    private static long RunOffset(TrackMeta meta, int source, int channel, long start) =>
        (((long)source * meta.Channels + channel) * meta.NumSamples + start) * 2;

    /// <summary>
    /// Commits one chunk: samples first, flushed to disk, then the ready flag (<c>meta.json</c> replaced atomically).
    /// <paramref name="stems"/> is planar float32 <c>[S][channels][n]</c> with <c>n</c> the chunk's length, the layout
    /// <see cref="Engine.ISeparator.SeparateChunk"/> writes. Samples are clamped to [-1, 1] on the way to int16.
    /// </summary>
    /// <remarks>
    /// Needs the track's writer lock; it is taken here if this library does not hold it yet and given up when the last
    /// chunk is committed. A crash between the samples and the flag leaves samples with no flag (the chunk is just
    /// recomputed); a flag is never set before its samples are on disk.
    /// </remarks>
    /// <exception cref="WriterLockHeldException">Another process holds the lock.</exception>
    /// <exception cref="WriterLockLostException">A takeover happened underneath us; nothing was flagged.</exception>
    public void WriteChunk(string id, int index, ReadOnlySpan<float> stems)
    {
        lock (_gate)
        {
            Meta(id); // also looks for "deleted", as before every chunk
            if (!AcquireWriter(id)) throw new WriterLockHeldException(id);
            var meta = Meta(id);
            var (start, end) = meta.Bounds(index);
            int n = checked((int)(end - start));
            int runs = meta.Sources.Length * meta.Channels;
            if (stems.Length != runs * n)
                throw new ArgumentException($"chunk {index}: expected {runs * n} samples ({meta.Sources.Length} stems x {meta.Channels} channels x {n}), got {stems.Length}", nameof(stems));

            AssertHeld(id); // do not write samples under a lock that was taken over
            using (var handle = File.OpenHandle(Path.Combine(Dir(id), LibraryFormat.StemsFile), FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            {
                var bytes = new byte[n * 2];
                for (int s = 0; s < meta.Sources.Length; s++)
                {
                    for (int c = 0; c < meta.Channels; c++)
                    {
                        var run = stems.Slice((s * meta.Channels + c) * n, n);
                        for (int i = 0; i < n; i++) BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2, 2), Int16Pcm.ToInt16(run[i]));
                        RandomAccess.Write(handle, bytes, RunOffset(meta, s, c, start));
                    }
                }
                RandomAccess.FlushToDisk(handle);
            }

            meta.ChunksReady[index] = true;
            double previousLastUsed = meta.LastUsed;
            meta.LastUsed = UnixNow();
            try
            {
                SaveMeta(id);
            }
            catch
            {
                meta.ChunksReady[index] = false;
                meta.LastUsed = previousLastUsed;
                throw;
            }
            if (meta.IsComplete) ReleaseLocked(id);
        }
    }

    /// <summary>Samples per channel of a chunk (the last chunk may be short).</summary>
    public int ChunkLength(string id, int index)
    {
        var (start, end) = ChunkBounds(id, index);
        return checked((int)(end - start));
    }

    /// <summary>Reads a separated chunk into <paramref name="dest"/> as planar float32 <c>[S][channels][n]</c> and touches <c>used</c>.</summary>
    /// <exception cref="ChunkNotReadyException">The chunk is not separated yet.</exception>
    public void ReadChunk(string id, int index, Span<float> dest)
    {
        TrackMeta meta;
        long start, end;
        lock (_gate)
        {
            meta = Meta(id);
            (start, end) = meta.Bounds(index);
            if (!meta.ChunksReady[index]) throw new ChunkNotReadyException(id, index);
            WriteUsed(id);
        }
        int n = checked((int)(end - start));
        int runs = meta.Sources.Length * meta.Channels;
        if (dest.Length != runs * n)
            throw new ArgumentException($"chunk {index}: expected room for {runs * n} samples, got {dest.Length}", nameof(dest));

        using var handle = OpenStemsForRead(id);
        var bytes = new byte[n * 2];
        for (int s = 0; s < meta.Sources.Length; s++)
        {
            for (int c = 0; c < meta.Channels; c++)
            {
                ReadFully(handle, bytes, RunOffset(meta, s, c, start), id);
                var run = dest.Slice((s * meta.Channels + c) * n, n);
                for (int i = 0; i < n; i++) run[i] = Int16Pcm.ToFloat(BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(i * 2, 2)));
            }
        }
    }

    /// <summary>Reads a separated chunk into a new array.</summary>
    public float[] ReadChunk(string id, int index)
    {
        TrackInfo info = Info(id);
        var dest = new float[info.Sources.Count * info.Channels * ChunkLength(id, index)];
        ReadChunk(id, index, dest);
        return dest;
    }

    private SafeFileHandle OpenStemsForRead(string id) =>
        File.OpenHandle(Path.Combine(Dir(id), LibraryFormat.StemsFile), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static void ReadFully(SafeFileHandle handle, byte[] buffer, long offset, string id)
    {
        int got = 0;
        while (got < buffer.Length)
        {
            int read = RandomAccess.Read(handle, buffer.AsSpan(got), offset + got);
            if (read == 0) throw new InvalidDataException($"stems.i16 of {id} is shorter than its meta.json says");
            got += read;
        }
    }

    // ------------------------------------------------------------------------------------------- peaks

    /// <summary>
    /// Writes the waveform overview (<c>peaks.json</c>) atomically. Needs no lock. Does nothing where this version may not
    /// write: in a read-only library, and for a song in a newer format.
    /// </summary>
    public void WritePeaks(string id, Peaks peaks)
    {
        lock (_gate)
        {
            if (Meta(id).IsReadOnly || !CanWrite()) return;
            LibraryIo.WriteAtomic(_files, Path.Combine(Dir(id), LibraryFormat.PeaksFile), PeaksCalculator.ToJson(peaks));
        }
    }

    /// <summary>True when <c>peaks.json</c> exists.</summary>
    public bool HasPeaks(string id)
    {
        lock (_gate)
        {
            Meta(id);
            return File.Exists(Path.Combine(Dir(id), LibraryFormat.PeaksFile));
        }
    }

    /// <summary>Reads <c>peaks.json</c>.</summary>
    /// <exception cref="FileNotFoundException">The track has no peaks yet.</exception>
    public Peaks ReadPeaks(string id)
    {
        string path;
        lock (_gate)
        {
            Meta(id);
            path = Path.Combine(Dir(id), LibraryFormat.PeaksFile);
        }
        if (!File.Exists(path)) throw new FileNotFoundException($"no peaks for {id}", path);
        return PeaksCalculator.FromJson(LibraryIo.ReadAllBytes(path));
    }

    /// <summary>
    /// Which decoder made the track's samples: the one named in its <c>decoder</c> file, or <see cref="DecoderKind.Ffmpeg"/>
    /// when there is none (a track from the web version, or from before the built-in decoder).
    /// </summary>
    /// <exception cref="SongLibraryException">The file names a decoder this version does not know.</exception>
    public DecoderKind DecoderOf(string id)
    {
        lock (_gate) Meta(id);
        string word = SongReader.DecoderWord(Dir(id));
        return DecoderNames.KindOf(word) ?? throw new SongLibraryException(LibraryProblem.UnknownDecoder, word);
    }

    /// <summary>True when the track's <c>decoder</c> file says exactly this; false for any other word, known or not.</summary>
    public bool IsDecoder(string id, DecoderKind kind)
    {
        lock (_gate) Meta(id);
        return SongReader.DecoderWord(Dir(id)) == DecoderNames.Of(kind);
    }

    /// <summary>
    /// Records which decoder made the track's samples (<see cref="DecoderOf"/>). Only the built-in decoder leaves a file:
    /// ffmpeg is what a missing file means, so a track the web version could also have made looks exactly as it would there.
    /// Needs the writer lock, and takes it for the moment when this library does not hold it.
    /// </summary>
    /// <exception cref="WriterLockHeldException">Another process is separating the track.</exception>
    public void SetDecoder(string id, DecoderKind kind)
    {
        lock (_gate)
        {
            Meta(id);
            bool already = _held.ContainsKey(id);
            if (!AcquireWriter(id)) throw new WriterLockHeldException(id);
            try { WriteDecoder(Dir(id), kind); }
            finally { if (!already) ReleaseLocked(id); }
        }
    }

    private void WriteDecoder(string folder, DecoderKind kind)
    {
        string path = Path.Combine(folder, LibraryFormat.DecoderFile);
        if (kind == DecoderKind.Ffmpeg) LibraryIo.Retry(() => File.Delete(path));
        else LibraryIo.WriteAtomic(_files, path, System.Text.Encoding.ASCII.GetBytes(DecoderNames.Of(kind) + "\n"));
    }

    /// <summary>Computes the peaks of <paramref name="wav"/> and writes them if the track has none yet.</summary>
    public void EnsurePeaks(string id, AudioBuffer wav)
    {
        if (!HasPeaks(id) && !Info(id).IsNewer && Access == LibraryAccess.ReadWrite) WritePeaks(id, PeaksCalculator.Compute(wav));
    }

    // ----------------------------------------------------------------------------------------- export

    private (TrackMeta Meta, int Index) StemOf(string id, string stem)
    {
        var meta = Meta(id);
        int index = Array.IndexOf(meta.Sources, stem);
        if (index < 0) throw new KeyNotFoundException($"{id} has no stem '{stem}'");
        return (meta, index);
    }

    /// <summary>Byte length of the WAV that <see cref="WriteStemWav"/> writes (for a Content-Length).</summary>
    public long StemWavSize(string id, string stem)
    {
        lock (_gate)
        {
            var (meta, _) = StemOf(id, stem);
            return LibraryFormat.WavHeaderBytes + meta.NumSamples * meta.Channels * 2;
        }
    }

    /// <summary>
    /// Writes one full stem of a finished track as a 16-bit PCM WAV, straight from <c>stems.i16</c> a block at a time
    /// (memory use is one block, not the whole stem). Touches <c>used</c>.
    /// </summary>
    /// <exception cref="TrackIncompleteException">Some chunk is not separated yet; nothing is written.</exception>
    public void WriteStemWav(string id, string stem, Stream destination, int blockSamples = 1 << 18, CancellationToken ct = default)
    {
        TrackMeta meta;
        int stemIndex;
        lock (_gate)
        {
            (meta, stemIndex) = StemOf(id, stem);
            if (!meta.IsComplete) throw new TrackIncompleteException(id);
            WriteUsed(id);
        }
        long total = meta.NumSamples;
        WriteWavHeader(destination, total, meta.Channels, meta.SampleRate);

        using var handle = OpenStemsForRead(id);
        var run = new byte[blockSamples * 2];
        var interleaved = new byte[blockSamples * meta.Channels * 2];
        for (long start = 0; start < total; start += blockSamples)
        {
            ct.ThrowIfCancellationRequested();
            int n = (int)Math.Min(blockSamples, total - start);
            for (int c = 0; c < meta.Channels; c++)
            {
                var slice = run.AsSpan(0, n * 2);
                ReadFullySpan(handle, slice, RunOffset(meta, stemIndex, c, start), id);
                for (int i = 0; i < n; i++)
                {
                    int o = (i * meta.Channels + c) * 2;
                    interleaved[o] = slice[i * 2];
                    interleaved[o + 1] = slice[i * 2 + 1];
                }
            }
            destination.Write(interleaved, 0, n * meta.Channels * 2);
        }
    }

    private static void WriteWavHeader(Stream destination, long frames, int channels, int sampleRate)
    {
        long dataBytes = frames * channels * 2;
        if (dataBytes + 36 > uint.MaxValue) throw new NotSupportedException("this stem is too long for a WAV file");

        Span<byte> header = stackalloc byte[LibraryFormat.WavHeaderBytes];
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], (uint)(36 + dataBytes));
        "WAVEfmt "u8.CopyTo(header[8..]);
        BinaryPrimitives.WriteUInt32LittleEndian(header[16..], 16);
        BinaryPrimitives.WriteUInt16LittleEndian(header[20..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(header[22..], (ushort)channels);
        BinaryPrimitives.WriteUInt32LittleEndian(header[24..], (uint)sampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(header[28..], (uint)(sampleRate * channels * 2));
        BinaryPrimitives.WriteUInt16LittleEndian(header[32..], (ushort)(channels * 2));
        BinaryPrimitives.WriteUInt16LittleEndian(header[34..], 16);
        "data"u8.CopyTo(header[36..]);
        BinaryPrimitives.WriteUInt32LittleEndian(header[40..], (uint)dataBytes);
        destination.Write(header);
    }

    /// <summary>Writes one full stem of a finished track to <paramref name="destPath"/> as a WAV file (temp file, then rename).</summary>
    public void ExportStemWav(string id, string stem, string destPath, CancellationToken ct = default) =>
        WriteThenRename(destPath, file => WriteStemWav(id, stem, file, ct: ct));

    private static void WriteThenRename(string destPath, Action<Stream> write)
    {
        var temp = destPath + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None)) write(file);
            File.Move(temp, destPath, overwrite: true);
        }
        finally
        {
            try { File.Delete(temp); } catch (IOException) { }
        }
    }

    /// <summary>
    /// Several stems of a finished track added up at their own level, as interleaved stereo float32 blocks: the rule in
    /// "Mixing", <c>docs/library-format.md</c>, by <see cref="PartMixer"/>. Not clipped, so a sample can pass full scale.
    /// Reads lazily, a block at a time.
    /// </summary>
    /// <exception cref="TrackIncompleteException">Some chunk is not separated yet.</exception>
    public IEnumerable<ReadOnlyMemory<float>> ReadMixBlocks(string id, IReadOnlyCollection<string> stems, int blockSamples = 1 << 16)
    {
        TrackInfo info;
        lock (_gate)
        {
            foreach (string stem in stems) StemOf(id, stem);
            info = Info(id);
            if (!info.Complete) throw new TrackIncompleteException(id);
            WriteUsed(id);
        }
        var inputs = PartMixer.StemsOf(info, Dir(id)).Where((_, i) => stems.Contains(info.Sources[i])).ToList();
        return ReadMixBlocksCore(inputs, info.NumSamples, blockSamples);
    }

    private static IEnumerable<ReadOnlyMemory<float>> ReadMixBlocksCore(IReadOnlyList<MixInput> inputs, long total, int blockSamples)
    {
        var gains = PartMixer.GainsFor(inputs, null);
        float[] left = new float[blockSamples], right = new float[blockSamples], block = new float[blockSamples * 2];
        for (long start = 0; start < total; start += blockSamples)
        {
            int n = (int)Math.Min(blockSamples, total - start);
            PartMixer.Mix(inputs, gains, start, left.AsSpan(0, n), right.AsSpan(0, n));
            for (int i = 0; i < n; i++) (block[i * 2], block[i * 2 + 1]) = (left[i], right[i]);
            yield return block.AsMemory(0, n * 2);
        }
    }

    /// <summary>
    /// Writes interleaved float32 blocks as a 16-bit PCM WAV file (temp file, then rename). Samples are held to full scale.
    /// </summary>
    public static void ExportWav(IEnumerable<ReadOnlyMemory<float>> interleavedBlocks, long frames, int channels, int sampleRate, string destPath, CancellationToken ct = default) =>
        WriteThenRename(destPath, file =>
        {
            WriteWavHeader(file, frames, channels, sampleRate);
            byte[] bytes = [];
            foreach (var block in interleavedBlocks)
            {
                ct.ThrowIfCancellationRequested();
                var samples = block.Span;
                if (bytes.Length < samples.Length * 2) bytes = new byte[samples.Length * 2];
                for (int i = 0; i < samples.Length; i++) BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2, 2), Int16Pcm.ToInt16(samples[i]));
                file.Write(bytes, 0, samples.Length * 2);
            }
        });

    /// <summary>
    /// One full stem of a finished track as interleaved float32 blocks (L R L R ...), for encoders such as
    /// <see cref="FfmpegEncoder"/>. Reads lazily, a block at a time.
    /// </summary>
    /// <exception cref="TrackIncompleteException">Some chunk is not separated yet.</exception>
    public IEnumerable<ReadOnlyMemory<float>> ReadStemBlocks(string id, string stem, int blockSamples = 1 << 16)
    {
        TrackMeta meta;
        int stemIndex;
        lock (_gate)
        {
            (meta, stemIndex) = StemOf(id, stem);
            if (!meta.IsComplete) throw new TrackIncompleteException(id);
            WriteUsed(id);
        }
        return ReadStemBlocksCore(id, meta, stemIndex, blockSamples);
    }

    private IEnumerable<ReadOnlyMemory<float>> ReadStemBlocksCore(string id, TrackMeta meta, int stemIndex, int blockSamples)
    {
        using var handle = OpenStemsForRead(id);
        var run = new byte[blockSamples * 2];
        var block = new float[blockSamples * meta.Channels];
        for (long start = 0; start < meta.NumSamples; start += blockSamples)
        {
            int n = (int)Math.Min(blockSamples, meta.NumSamples - start);
            for (int c = 0; c < meta.Channels; c++)
            {
                var slice = run.AsSpan(0, n * 2);
                ReadFullySpan(handle, slice, RunOffset(meta, stemIndex, c, start), id);
                for (int i = 0; i < n; i++)
                    block[i * meta.Channels + c] = Int16Pcm.ToFloat(BinaryPrimitives.ReadInt16LittleEndian(slice[(i * 2)..]));
            }
            yield return block.AsMemory(0, n * meta.Channels);
        }
    }

    private static void ReadFullySpan(SafeFileHandle handle, Span<byte> buffer, long offset, string id)
    {
        int got = 0;
        while (got < buffer.Length)
        {
            int read = RandomAccess.Read(handle, buffer[got..], offset + got);
            if (read == 0) throw new InvalidDataException($"stems.i16 of {id} is shorter than its meta.json says");
            got += read;
        }
    }
}
