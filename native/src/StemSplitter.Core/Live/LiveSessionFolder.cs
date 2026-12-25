using System.Buffers.Binary;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using StemSplitter.Core.Library;

namespace StemSplitter.Core.Live;

/// <summary>
/// What a crashed session's folder needs to become a library track again: written next to the audio when the session
/// starts (<see cref="LiveSessionFolder.MetaFile"/>), because the audio files alone do not say which model made them or
/// what the stems are called.
/// </summary>
/// <param name="Title">The track title the session would be kept under.</param>
/// <param name="Model">The model id.</param>
/// <param name="Sources">Stem names in model order.</param>
/// <param name="SampleRate">Frames per second of the stems.</param>
public sealed record LiveSessionMeta(string Title, string Model, IReadOnlyList<string> Sources, int SampleRate);

/// <summary>
/// The growing folder a live session writes when it keeps its stems: <c>stems.i16</c> (the separated stems as int16
/// little-endian, interleaved frames of S × 2, appended as they become final) and <c>source.wav</c> (the captured mix,
/// 16-bit PCM stereo at 44.1 kHz). It lives in the library root under a name starting with a dot, which both the C# and
/// Python libraries skip, so a session in progress is never seen as a track. <see cref="Finalize"/> turns it into a
/// library track (<c>kind: "capture"</c>, <c>pinned: true</c>) and deletes it.
/// </summary>
/// <remarks>One thread appends stems and mix (the session's worker); any thread may read stems back for replay.</remarks>
public sealed class LiveSessionFolder : IDisposable
{
    /// <summary>Folder name prefix: <c>.live-</c> followed by the future track id.</summary>
    public const string Prefix = ".live-";

    /// <summary>The stems file name.</summary>
    public const string StemsFile = "stems.i16";

    /// <summary>The captured mix file name.</summary>
    public const string SourceFile = "source.wav";

    /// <summary>The recovery notes: title, model and stem names (<see cref="LiveSessionMeta"/> as JSON).</summary>
    public const string MetaFile = "session.json";

    private const int Channels = 2;
    private const int WavHeader = 44;

    private readonly object _readGate = new();
    private readonly int _width;
    private readonly FileStream _stems;
    private readonly FileStream _source;
    private readonly LiveFolderLock _lock;
    private SafeFileHandle? _reader;
    private byte[] _scratch = [];
    private long _stemFrames;
    private long _mixFrames;
    private bool _closed;

    /// <summary>
    /// Creates the folder for a session that will become track <paramref name="trackId"/>. With <paramref name="meta"/> the
    /// folder can be turned into a track again after a crash (<see cref="Reopen"/>); without it a crashed folder is deleted.
    /// </summary>
    public LiveSessionFolder(string libraryRoot, string trackId, int stems, int sampleRate, LiveSessionMeta? meta = null)
    {
        TrackId = trackId;
        StemCount = stems;
        SampleRate = sampleRate;
        _width = stems * Channels;
        Path = System.IO.Path.Combine(libraryRoot, Prefix + trackId);
        Directory.CreateDirectory(Path);
        // The lock goes first: another process's recovery pass skips the folder from here on.
        _lock = LiveFolderLock.TryAcquire(Path) ?? throw new IOException($"The live session folder {Path} is held by another session.");
        try
        {
            _stems = new FileStream(System.IO.Path.Combine(Path, StemsFile), FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            _source = new FileStream(System.IO.Path.Combine(Path, SourceFile), FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            _source.Write(WavHeaderBytes(0, sampleRate));
            _source.Flush();
            if (meta is not null) File.WriteAllText(System.IO.Path.Combine(Path, MetaFile), JsonSerializer.Serialize(meta));
        }
        catch
        {
            _stems?.Dispose();
            _source?.Dispose();
            _lock.Dispose();
            throw;
        }
    }

    private LiveSessionFolder(string path, string trackId, LiveSessionMeta meta, long frames, LiveFolderLock folderLock)
    {
        _lock = folderLock;
        Path = path;
        TrackId = trackId;
        StemCount = meta.Sources.Count;
        SampleRate = meta.SampleRate;
        _width = StemCount * Channels;
        _stems = new FileStream(System.IO.Path.Combine(path, StemsFile), FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        _source = new FileStream(System.IO.Path.Combine(path, SourceFile), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        _stems.SetLength(frames * _width * 2);
        _source.SetLength(WavHeader + frames * Channels * 2);
        _stems.Seek(0, SeekOrigin.End);
        _source.Seek(0, SeekOrigin.End);
        _stemFrames = frames;
        _mixFrames = frames;
    }

    /// <summary>
    /// Opens the folder a crashed session left behind, cut back to the audio that was both captured and separated (the
    /// shorter of the two files, whole frames only). Null when the folder has no readable recovery notes or no audio
    /// files; the caller deletes it then. <see cref="Finalize"/> turns the result into a library track.
    /// </summary>
    public static LiveSessionFolder? Reopen(string folderPath, out LiveSessionMeta? meta)
    {
        meta = null;
        string trackId = System.IO.Path.GetFileName(folderPath.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar));
        if (!trackId.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        trackId = trackId[Prefix.Length..];
        string metaPath = System.IO.Path.Combine(folderPath, MetaFile);
        string stemsPath = System.IO.Path.Combine(folderPath, StemsFile);
        string sourcePath = System.IO.Path.Combine(folderPath, SourceFile);
        if (!File.Exists(metaPath) || !File.Exists(stemsPath) || !File.Exists(sourcePath)) return null;
        try
        {
            meta = JsonSerializer.Deserialize<LiveSessionMeta>(LibraryIo.ReadAllBytes(metaPath));
        }
        catch (JsonException) { return null; }
        if (meta is null || meta.Sources is null || meta.Sources.Count == 0 || meta.SampleRate <= 0 || string.IsNullOrEmpty(meta.Model)) return null;

        long stemFrames = new FileInfo(stemsPath).Length / (meta.Sources.Count * Channels * 2);
        long mixFrames = Math.Max(0, (new FileInfo(sourcePath).Length - WavHeader) / (Channels * 2));
        // Hold the folder while it is opened: a second process recovering it at the same moment gets "held" instead.
        var folderLock = LiveFolderLock.TryAcquire(folderPath) ?? throw new IOException($"The live session folder {folderPath} is held by another session.");
        try { return new LiveSessionFolder(folderPath, trackId, meta, Math.Min(stemFrames, mixFrames), folderLock); }
        catch { folderLock.Dispose(); throw; }
    }

    /// <summary>The folder.</summary>
    public string Path { get; }

    /// <summary>The library track id the session becomes.</summary>
    public string TrackId { get; }

    /// <summary>Stems per frame.</summary>
    public int StemCount { get; }

    /// <summary>Frames per second.</summary>
    public int SampleRate { get; }

    /// <summary>Stem frames written (and readable).</summary>
    public long StemFrames => Interlocked.Read(ref _stemFrames);

    /// <summary>Mix frames written.</summary>
    public long MixFrames => _mixFrames;

    /// <summary>Appends a run of final stems, planar <c>[S][2][length]</c> as the grid emits them.</summary>
    public void AppendStems(ReadOnlySpan<float> planar, int length)
    {
        int bytes = length * _width * 2;
        if (_scratch.Length < bytes) _scratch = new byte[bytes];
        var span = _scratch.AsSpan(0, bytes);
        for (int f = 0; f < length; f++)
            for (int k = 0; k < _width; k++)
                BinaryPrimitives.WriteInt16LittleEndian(span.Slice((f * _width + k) * 2, 2), Int16Pcm.ToInt16(planar[k * length + f]));
        _stems.Write(span);
        _stems.Flush();
        Interlocked.Add(ref _stemFrames, length);
    }

    /// <summary>Appends captured mix frames (interleaved stereo float, written as 16-bit PCM).</summary>
    public void AppendMix(ReadOnlySpan<float> interleavedStereo)
    {
        int frames = interleavedStereo.Length / Channels;
        var bytes = new byte[frames * Channels * 2];
        for (int i = 0; i < frames * Channels; i++)
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2, 2), ToPcm16(interleavedStereo[i]));
        _source.Write(bytes);
        _mixFrames += frames;
    }

    /// <summary>
    /// Reads stem frames <c>[start, start + frames)</c> (all of them written already) into interleaved float frames of
    /// S × 2, as the library would give them back (int16 / 32767).
    /// </summary>
    public void ReadStems(long start, Span<float> interleaved, int frames)
    {
        if (start < 0 || start + frames > StemFrames) throw new ArgumentOutOfRangeException(nameof(start), "Those frames are not written yet.");
        int bytes = frames * _width * 2;
        lock (_readGate)
        {
            _reader ??= File.OpenHandle(System.IO.Path.Combine(Path, StemsFile), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[bytes];
            int got = 0;
            while (got < bytes)
            {
                int n = RandomAccess.Read(_reader, buffer.AsSpan(got), start * _width * 2 + got);
                if (n <= 0) throw new EndOfStreamException("The session's stems file is shorter than recorded.");
                got += n;
            }
            for (int i = 0; i < frames * _width; i++)
                interleaved[i] = Int16Pcm.ToFloat(BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(i * 2, 2)));
        }
    }

    /// <summary>
    /// Turns the session into a library track: the captured mix as <c>source.wav</c>, the stems chunk by chunk (each
    /// flushed before its flag), the peaks of the mix, <c>kind: "capture"</c> and <c>pinned: true</c>. Deletes the
    /// folder afterwards. Returns null for a session with no audio (the folder is deleted all the same). If the library
    /// refuses (no free space, a newer format), the folder stays, and the recovery pass of the next start tries again.
    /// </summary>
    public TrackInfo? Finalize(StemLibrary library, string title, string model, IReadOnlyList<string> sources, int chunkSamples = StemLibraryOptions.DefaultChunkSamples)
    {
        ArgumentNullException.ThrowIfNull(library);
        long n = StemFrames;
        if (n != _mixFrames) throw new InvalidOperationException($"The session has {n} stem frames but {_mixFrames} mix frames.");
        Close();
        try
        {
            if (n == 0)
            {
                Delete();
                return null;
            }
            var info = library.CreateTrack(new NewTrack(
                TrackId, title, model, sources, n, System.IO.Path.Combine(Path, SourceFile), chunkSamples,
                TrackKind.Capture, Pinned: true, SampleRate: SampleRate, Channels: Channels));

            var plan = info.Plan;
            var frames = new float[_width * Math.Min(chunkSamples, n)];
            var planar = new float[frames.Length];
            for (int index = 0; index < plan.NumChunks; index++)
            {
                if (info.ChunksReady[index]) continue; // finishing what a crash interrupted
                var (start, end) = plan.Bounds(index);
                int len = (int)(end - start);
                ReadStems(start, frames, len);
                for (int f = 0; f < len; f++)
                    for (int k = 0; k < _width; k++)
                        planar[k * len + f] = frames[f * _width + k];
                library.WriteChunk(TrackId, index, planar.AsSpan(0, _width * len));
            }
            library.WritePeaks(TrackId, MixPeaks(System.IO.Path.Combine(Path, SourceFile), n));
            Delete();
            return library.Info(TrackId);
        }
        finally
        {
            Dispose();
        }
    }

    /// <summary>Closes the files (the WAV header gets its final sizes). Safe to call twice.</summary>
    public void Close()
    {
        lock (_readGate)
        {
            if (_closed) return;
            _closed = true;
            _stems.Dispose();
            _source.Seek(0, SeekOrigin.Begin);
            _source.Write(WavHeaderBytes(_mixFrames, SampleRate));
            _source.Dispose();
            _lock.Dispose();
        }
    }

    /// <summary>Closes the files and removes the folder.</summary>
    public void Delete()
    {
        Close();
        lock (_readGate)
        {
            _reader?.Dispose();
            _reader = null;
        }
        LibraryIo.Discard(System.IO.Path.GetDirectoryName(Path)!, Path, TrackId); // refused: the recovery pass of the next start removes it
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Close();
        lock (_readGate)
        {
            _reader?.Dispose();
            _reader = null;
        }
    }

    /// <summary>
    /// The peaks of a 16-bit stereo WAV of <paramref name="frames"/> frames, step for step as
    /// <see cref="PeaksCalculator.Compute"/> computes them on the decode of that file (ffmpeg decodes 16-bit PCM as
    /// <c>x / 32768</c>), streamed so a long session never needs the whole mix in memory.
    /// </summary>
    public static Peaks MixPeaks(string wavPath, long frames)
    {
        long count = Math.Min(LibraryFormat.PeakBuckets, frames);
        if (count <= 0) return new Peaks(0, Array.Empty<double>(), Array.Empty<double>());
        double step = (double)frames / count;
        var min = new double[count];
        var max = new double[count];
        using var stream = new FileStream(wavPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        stream.Seek(WavHeader, SeekOrigin.Begin);
        var buffer = new byte[4 * 8192];
        long i = 0, bucket = 0;
        long end = count == 1 ? frames : (long)(1 * step);
        float lo = 0, hi = 0;
        bool first = true;
        while (i < frames)
        {
            int want = (int)Math.Min(buffer.Length / 4, frames - i) * 4;
            stream.ReadExactly(buffer, 0, want);
            for (int o = 0; o < want; o += 4, i++)
            {
                float l = BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(o, 2)) / 32768f;
                float r = BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(o + 2, 2)) / 32768f;
                float v = l;
                v += r;
                v /= 2f;
                if (first) { lo = hi = v; first = false; }
                else
                {
                    if (v < lo) lo = v;
                    if (v > hi) hi = v;
                }
                if (i + 1 == end)
                {
                    min[bucket] = PeaksCalculator.Round4(lo);
                    max[bucket] = PeaksCalculator.Round4(hi);
                    bucket++;
                    first = true;
                    end = bucket + 1 == count ? frames : (long)((bucket + 1) * step);
                }
            }
        }
        return new Peaks((int)count, min, max);
    }

    /// <summary>Float to 16-bit PCM as ffmpeg converts it: scale by 32768, round, clamp.</summary>
    private static short ToPcm16(float x)
    {
        if (float.IsNaN(x)) return 0;
        double v = Math.Round(x * 32768.0, MidpointRounding.ToEven);
        return (short)Math.Clamp(v, short.MinValue, short.MaxValue);
    }

    private static byte[] WavHeaderBytes(long frames, int sampleRate)
    {
        long data = frames * Channels * 2;
        uint dataSize = (uint)Math.Min(data, uint.MaxValue - 36);
        var h = new byte[WavHeader];
        "RIFF"u8.CopyTo(h);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(4), dataSize + 36);
        "WAVE"u8.CopyTo(h.AsSpan(8));
        "fmt "u8.CopyTo(h.AsSpan(12));
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(16), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(20), 1); // PCM
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(22), Channels);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(24), (uint)sampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(28), (uint)(sampleRate * Channels * 2));
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(32), Channels * 2);
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(34), 16);
        "data"u8.CopyTo(h.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(40), dataSize);
        return h;
    }
}
