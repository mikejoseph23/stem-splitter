using System.Buffers.Binary;

using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Audio;

/// <summary>How many frames to drop from the start of what a decoder returns, and how many to keep, so its output lines up with the file's real audio.</summary>
public readonly record struct Trim(long SkipFrames, long? KeepFrames)
{
    /// <summary>Nothing to trim.</summary>
    public static Trim None { get; } = new(0, null);
}

/// <summary>
/// Reads the gapless information that encoders write (the LAME header of an MP3, the edit list of an M4A) and says what
/// to trim from the output of a decoder that ignores it. Used where the operating system's decoder does not trim by
/// itself (Media Foundation on Windows), so the start and length match what ffmpeg, Core Audio and miniaudio give.
/// </summary>
public static class GaplessInfo
{
    private const int Mp3FrameSamples = 1152;
    private const int Mp3DecoderDelay = 528;

    /// <summary>
    /// Media Foundation's MP3 output: the Xing or Info frame is decoded as a frame of silence, and the first 528 samples
    /// of decoder delay are dropped. Returns what to trim so the audio starts at the encoder's first sample and ends at its last;
    /// <see cref="Trim.None"/> when the file has no such header.
    /// </summary>
    public static Trim Mp3(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var head = new byte[16384];
            int got = stream.Read(head, 0, 10);
            long audioStart = got >= 10 && head[0] == 'I' && head[1] == 'D' && head[2] == '3'
                ? 10 + ((head[6] << 21) | (head[7] << 14) | (head[8] << 7) | head[9])
                : 0;
            stream.Position = audioStart;
            got = stream.Read(head, 0, head.Length);
            // The first frame header: eleven set bits of sync.
            int start = -1;
            for (int i = 0; i + 4 <= Math.Min(got, 4096); i++)
                if (head[i] == 0xFF && (head[i + 1] & 0xE0) == 0xE0) { start = i; break; }
            if (start < 0) return Trim.None;

            int version = (head[start + 1] >> 3) & 3;   // 3 = MPEG1
            int channelMode = (head[start + 3] >> 6) & 3; // 3 = mono
            int sideInfo = version == 3 ? (channelMode == 3 ? 17 : 32) : (channelMode == 3 ? 9 : 17);
            int tag = start + 4 + sideInfo + ((head[start + 1] & 1) == 0 ? 2 : 0); // a CRC adds two bytes
            if (tag + 12 > got) return Trim.None;
            bool xing = (head[tag] == 'X' && head[tag + 1] == 'i' && head[tag + 2] == 'n' && head[tag + 3] == 'g') ||
                        (head[tag] == 'I' && head[tag + 1] == 'n' && head[tag + 2] == 'f' && head[tag + 3] == 'o');
            if (!xing) return Trim.None;

            long skip = Mp3Frame(version) - Mp3DecoderDelay; // the silent Xing frame, less the decoder delay already dropped
            uint flags = BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(tag + 4));
            int p = tag + 8;
            long frames = 0;
            if ((flags & 1) != 0) { if (p + 4 > got) return new Trim(skip, null); frames = BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(p)); p += 4; }
            if ((flags & 2) != 0) p += 4;
            if ((flags & 4) != 0) p += 100;
            if ((flags & 8) != 0) p += 4;
            // The LAME extension: 9 bytes of version, 12 bytes of settings before the delay and padding fields.
            int lame = p;
            if (lame + 24 > got || !IsLameTag(head, lame)) return new Trim(skip, null);
            int packed = (head[lame + 21] << 16) | (head[lame + 22] << 8) | head[lame + 23];
            int delay = packed >> 12, padding = packed & 0xFFF;
            long samplesPerFrame = Mp3Frame(version);
            long keep = frames > 0 ? frames * samplesPerFrame - padding - delay : -1;
            return new Trim(skip + delay + Mp3DecoderDelay + 1, keep > 0 ? keep : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Trim.None;
        }
    }

    // The encoder's name opens the extension: LAME itself, or the ffmpeg libraries that wrap it.
    private static bool IsLameTag(byte[] head, int at) =>
        head[at] == 'L' && ((head[at + 1] == 'A' && head[at + 2] == 'M' && head[at + 3] == 'E') ||
                            (head[at + 1] == 'a' && head[at + 2] == 'v' && (head[at + 3] == 'f' || head[at + 3] == 'c')));

    private static int Mp3Frame(int version) => version == 3 ? Mp3FrameSamples : 576;

    /// <summary>
    /// AAC in MP4 or M4A: the decoder's output begins with the encoder's priming samples, which the first entry of the edit
    /// list skips. The tail is left as it is, the way ffmpeg leaves it (the library trims or pads to the stored length).
    /// </summary>
    public static Trim M4a(string path, int sampleRate)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            long? mediaTime = null;
            uint timescale = 0;
            Walk(stream, 0, stream.Length, ref mediaTime, ref timescale, 0);
            if (mediaTime is not { } time || time <= 0)
            {
                long itunes = ITunesPriming(stream);
                return itunes > 0 ? new Trim(itunes, null) : Trim.None;
            }
            long skip = timescale > 0 && timescale != sampleRate ? time * sampleRate / timescale : time;
            return new Trim(skip, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        {
            return Trim.None;
        }
    }

    // Encoders that write no edit list (Apple's afconvert) put the priming in the iTunSMPB tag: " 00000000 00000840 000001CA ...".
    private static long ITunesPriming(FileStream stream)
    {
        const int Limit = 8 << 20;
        stream.Position = 0;
        var header = new byte[8];
        long at = 0;
        while (at + 8 <= stream.Length)
        {
            stream.Position = at;
            if (stream.Read(header, 0, 8) < 8) return 0;
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            if (size < 8 || at + size > stream.Length) return 0;
            if (header[4] == 'm' && header[5] == 'o' && header[6] == 'o' && header[7] == 'v')
            {
                var moov = new byte[Math.Min(size - 8, Limit)];
                int n = stream.Read(moov, 0, moov.Length);
                int tag = moov.AsSpan(0, n).IndexOf("iTunSMPB"u8);
                if (tag < 0) return 0;
                var text = System.Text.Encoding.ASCII.GetString(moov, tag + 8, Math.Min(n - tag - 8, 160));
                var m = System.Text.RegularExpressions.Regex.Match(text, @"\s([0-9A-Fa-f]{8})\s([0-9A-Fa-f]{8})\s");
                return m.Success ? Convert.ToInt64(m.Groups[2].Value, 16) : 0;
            }
            at += size;
        }
        return 0;
    }

    // Containers that hold what is looked for: moov > trak > (edts > elst) and (mdia > mdhd).
    private static void Walk(FileStream stream, long start, long end, ref long? mediaTime, ref uint timescale, int depth)
    {
        var header = new byte[16];
        long at = start;
        while (at + 8 <= end && depth < 6)
        {
            stream.Position = at;
            if (stream.Read(header, 0, 8) < 8) return;
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            string kind = System.Text.Encoding.ASCII.GetString(header, 4, 4);
            long body = at + 8;
            if (size == 1) { if (stream.Read(header, 8, 8) < 8) return; size = (long)BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(8)); body = at + 16; }
            else if (size == 0) size = end - at;
            if (size < 8 || at + size > end) return;
            long next = at + size;
            switch (kind)
            {
                case "moov" or "trak" or "edts" or "mdia":
                    Walk(stream, body, next, ref mediaTime, ref timescale, depth + 1);
                    if (mediaTime is not null && timescale > 0) return;
                    break;
                case "mdhd" when timescale == 0:
                    {
                        var data = new byte[24];
                        stream.Position = body;
                        int n = stream.Read(data, 0, data.Length);
                        if (n >= 16) timescale = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(data[0] == 1 ? 20 : 12));
                        break;
                    }
                case "elst" when mediaTime is null:
                    {
                        var data = new byte[64];
                        stream.Position = body;
                        int n = stream.Read(data, 0, data.Length);
                        if (n < 8) break;
                        int version = data[0];
                        uint entries = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4));
                        int entrySize = version == 1 ? 20 : 12;
                        int offset = 8;
                        for (uint i = 0; i < entries && offset + entrySize <= n; i++, offset += entrySize)
                        {
                            long time = version == 1 ? BinaryPrimitives.ReadInt64BigEndian(data.AsSpan(offset + 8)) : BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(offset + 4));
                            if (time < 0) continue; // an empty edit: silence at the start, not priming
                            mediaTime = time;
                            break;
                        }
                        break;
                    }
            }
            at = next;
        }
    }
}

/// <summary>Drops a start and caps the length of another reader's output, in frames.</summary>
public sealed class TrimmedPcmReader : IPcmReader
{
    private readonly IPcmReader _inner;
    private long _toSkip;
    private long _remaining;

    /// <summary>Wraps <paramref name="inner"/>; <paramref name="trim"/> says what to drop and keep.</summary>
    public TrimmedPcmReader(IPcmReader inner, Trim trim)
    {
        _inner = inner;
        _toSkip = trim.SkipFrames;
        _remaining = trim.KeepFrames ?? long.MaxValue;
    }

    /// <inheritdoc />
    public int SampleRate => _inner.SampleRate;

    /// <inheritdoc />
    public int Channels => _inner.Channels;

    /// <inheritdoc />
    public int Read(Span<float> interleaved)
    {
        while (_toSkip > 0)
        {
            int want = (int)Math.Min(_toSkip, interleaved.Length / Channels);
            if (want <= 0) return 0;
            int got = _inner.Read(interleaved[..(want * Channels)]);
            if (got == 0) return 0;
            _toSkip -= got;
        }
        if (_remaining <= 0) return 0;
        int room = (int)Math.Min(_remaining, interleaved.Length / Channels);
        if (room <= 0) return 0;
        int read = _inner.Read(interleaved[..(room * Channels)]);
        _remaining -= read;
        return read;
    }

    /// <inheritdoc />
    public void Dispose() => _inner.Dispose();
}
