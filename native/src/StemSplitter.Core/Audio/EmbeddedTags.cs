using System.Buffers.Binary;
using System.Text;

namespace StemSplitter.Core.Audio;

/// <summary>
/// Reads the title and artist from the tags inside an MP3 (ID3v2), a FLAC file (Vorbis comments) or a WAV file (RIFF
/// INFO) with no program and no library, for the machines whose built-in decoder reads no tags (Linux). Anything it does
/// not understand gives no tag; it never throws.
/// </summary>
public static class EmbeddedTags
{
    private const int MaxTagBytes = 1 << 20;

    /// <summary>The tags of the file at <paramref name="path"/>, or <see cref="TrackTags.Empty"/>.</summary>
    public static TrackTags Read(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> head = stackalloc byte[12];
            int got = file.Read(head);
            if (got < 4) return TrackTags.Empty;
            file.Position = 0;
            if (head[0] == 'I' && head[1] == 'D' && head[2] == '3') return ReadId3(file);
            if (head[0] == 'f' && head[1] == 'L' && head[2] == 'a' && head[3] == 'C') return ReadFlac(file);
            if (got >= 12 && head[0] == 'R' && head[1] == 'I' && head[2] == 'F' && head[3] == 'F') return ReadRiff(file);
            return TrackTags.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        {
            return TrackTags.Empty;
        }
    }

    // ------------------------------------------------------------------------------------------ ID3v2

    private static TrackTags ReadId3(Stream file)
    {
        var header = new byte[10];
        if (file.Read(header) < 10) return TrackTags.Empty;
        int version = header[3];
        if (version is < 2 or > 4) return TrackTags.Empty;
        int size = Synchsafe(header.AsSpan(6, 4));
        if (size <= 0 || size > MaxTagBytes) return TrackTags.Empty;
        var body = new byte[size];
        int read = 0;
        while (read < size) { int n = file.Read(body, read, size - read); if (n <= 0) break; read += n; }
        int at = 0;
        if ((header[5] & 0x40) != 0 && version >= 3 && read >= 4) // extended header
            at = version == 4 ? Synchsafe(body.AsSpan(0, 4)) : 4 + BinaryPrimitives.ReadInt32BigEndian(body.AsSpan(0, 4));

        string? title = null, artist = null, albumArtist = null;
        int idLength = version == 2 ? 3 : 4;
        int frameHeader = version == 2 ? 6 : 10;
        while (at + frameHeader <= read)
        {
            if (body[at] == 0) break; // padding
            string id = Encoding.ASCII.GetString(body, at, idLength);
            int frameSize = version switch
            {
                2 => (body[at + 3] << 16) | (body[at + 4] << 8) | body[at + 5],
                3 => BinaryPrimitives.ReadInt32BigEndian(body.AsSpan(at + 4, 4)),
                _ => Synchsafe(body.AsSpan(at + 4, 4)),
            };
            at += frameHeader;
            if (frameSize <= 0 || at + frameSize > read) break;
            switch (id)
            {
                case "TIT2" or "TT2": title ??= Text(body.AsSpan(at, frameSize)); break;
                case "TPE1" or "TP1": artist ??= Text(body.AsSpan(at, frameSize)); break;
                case "TPE2" or "TP2": albumArtist ??= Text(body.AsSpan(at, frameSize)); break;
            }
            at += frameSize;
        }
        return Make(title, artist ?? albumArtist);
    }

    private static int Synchsafe(ReadOnlySpan<byte> b) => (b[0] & 0x7F) << 21 | (b[1] & 0x7F) << 14 | (b[2] & 0x7F) << 7 | (b[3] & 0x7F);

    /// <summary>An ID3 text frame: an encoding byte, then the text (the first value when there are several).</summary>
    private static string? Text(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 2) return null;
        byte encoding = frame[0];
        var data = frame[1..];
        string text = encoding switch
        {
            1 => Utf16(data),
            2 => Encoding.BigEndianUnicode.GetString(data),
            3 => Encoding.UTF8.GetString(data),
            _ => Encoding.Latin1.GetString(data),
        };
        int end = text.IndexOf('\0');
        return Clean(end < 0 ? text : text[..end]);
    }

    private static string Utf16(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE) return Encoding.Unicode.GetString(data[2..]);
        if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(data[2..]);
        return Encoding.Unicode.GetString(data);
    }

    // ------------------------------------------------------------------------------------------ FLAC

    private static TrackTags ReadFlac(Stream file)
    {
        file.Position = 4;
        var header = new byte[4];
        while (file.Read(header) == 4)
        {
            bool last = (header[0] & 0x80) != 0;
            int type = header[0] & 0x7F;
            int length = (header[1] << 16) | (header[2] << 8) | header[3];
            if (type == 4)
            {
                if (length > MaxTagBytes) return TrackTags.Empty;
                var block = new byte[length];
                int read = 0;
                while (read < length) { int n = file.Read(block, read, length - read); if (n <= 0) return TrackTags.Empty; read += n; }
                return VorbisComments(block);
            }
            if (last) break;
            file.Seek(length, SeekOrigin.Current);
        }
        return TrackTags.Empty;
    }

    private static TrackTags VorbisComments(byte[] block)
    {
        int at = 0;
        int Int32() { int v = BinaryPrimitives.ReadInt32LittleEndian(block.AsSpan(at, 4)); at += 4; return v; }
        if (block.Length < 8) return TrackTags.Empty;
        int vendor = Int32();
        if (vendor < 0 || at + vendor + 4 > block.Length) return TrackTags.Empty;
        at += vendor;
        int count = Int32();
        string? title = null, artist = null, albumArtist = null;
        for (int i = 0; i < count && at + 4 <= block.Length; i++)
        {
            int length = Int32();
            if (length < 0 || at + length > block.Length) break;
            var entry = Encoding.UTF8.GetString(block, at, length);
            at += length;
            int eq = entry.IndexOf('=');
            if (eq <= 0) continue;
            var value = Clean(entry[(eq + 1)..]);
            switch (entry[..eq].ToUpperInvariant())
            {
                case "TITLE": title ??= value; break;
                case "ARTIST": artist ??= value; break;
                case "ALBUMARTIST": albumArtist ??= value; break;
            }
        }
        return Make(title, artist ?? albumArtist);
    }

    // ------------------------------------------------------------------------------------------ RIFF (WAV)

    private static TrackTags ReadRiff(Stream file)
    {
        file.Position = 12;
        var header = new byte[8];
        string? title = null, artist = null;
        while (file.Read(header) == 8)
        {
            string id = Encoding.ASCII.GetString(header, 0, 4);
            long length = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4, 4));
            long padded = length + (length & 1);
            if (id == "LIST" && length is >= 4 and <= MaxTagBytes)
            {
                var list = new byte[length];
                if (file.Read(list) < length) break;
                if ((length & 1) != 0) file.Seek(1, SeekOrigin.Current);
                if (Encoding.ASCII.GetString(list, 0, 4) != "INFO") continue;
                int at = 4;
                while (at + 8 <= list.Length)
                {
                    string key = Encoding.ASCII.GetString(list, at, 4);
                    int size = BinaryPrimitives.ReadInt32LittleEndian(list.AsSpan(at + 4, 4));
                    at += 8;
                    if (size < 0 || at + size > list.Length) break;
                    var value = Clean(Encoding.UTF8.GetString(list, at, size).TrimEnd('\0'));
                    if (key == "INAM") title ??= value;
                    else if (key == "IART") artist ??= value;
                    at += size + (size & 1);
                }
                break;
            }
            if (id == "data" && padded > file.Length - file.Position) break;
            file.Seek(padded, SeekOrigin.Current);
        }
        return Make(title, artist);
    }

    private static TrackTags Make(string? title, string? artist) =>
        title is null && artist is null ? TrackTags.Empty : new TrackTags(title, artist);

    private static string? Clean(string? text) => text?.Trim() is { Length: > 0 } t ? t : null;
}
