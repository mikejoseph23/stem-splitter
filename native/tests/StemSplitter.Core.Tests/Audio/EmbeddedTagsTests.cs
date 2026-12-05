using System.Text;
using StemSplitter.Core.Audio;

namespace StemSplitter.Core.Tests;

/// <summary>The managed tag reader used where the OS decoder reads none: ID3v2 in MP3, Vorbis comments in FLAC, INFO in WAV.</summary>
public class EmbeddedTagsTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Write(string name, params byte[][] parts)
    {
        var path = Path.Combine(_temp.Path, name);
        File.WriteAllBytes(path, parts.SelectMany(p => p).ToArray());
        return path;
    }

    private static byte[] Synchsafe(int n) => [(byte)((n >> 21) & 0x7F), (byte)((n >> 14) & 0x7F), (byte)((n >> 7) & 0x7F), (byte)(n & 0x7F)];

    private static byte[] Id3Frame(string id, byte encoding, byte[] text, int version = 3)
    {
        var body = new byte[] { encoding }.Concat(text).ToArray();
        var size = version == 4 ? Synchsafe(body.Length) : new[] { (byte)0, (byte)0, (byte)(body.Length >> 8), (byte)body.Length };
        return [.. Encoding.ASCII.GetBytes(id), .. size, 0, 0, .. body];
    }

    private static byte[] Id3(int version, params byte[][] frames)
    {
        var all = frames.SelectMany(f => f).Concat(new byte[10]).ToArray(); // padding
        return [.. "ID3"u8.ToArray(), (byte)version, 0, 0, .. Synchsafe(all.Length), .. all];
    }

    [Theory]
    [InlineData(3, 0)]  // Latin-1
    [InlineData(3, 1)]  // UTF-16 with a byte order mark
    [InlineData(4, 3)]  // UTF-8
    public void An_mp3_gives_its_title_and_artist_in_any_id3_text_encoding(int version, int encoding)
    {
        byte[] Text(string s) => encoding switch
        {
            1 => [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(s)],
            3 => Encoding.UTF8.GetBytes(s),
            _ => Encoding.Latin1.GetBytes(s),
        };
        var path = Write("a.mp3", Id3(version, Id3Frame("TIT2", (byte)encoding, Text("Café Song"), version), Id3Frame("TPE1", (byte)encoding, Text("The Band"), version)), new byte[] { 0xFF, 0xFB, 0x90, 0 });
        Assert.Equal(new TrackTags("Café Song", "The Band"), EmbeddedTags.Read(path));
    }

    [Fact]
    public void The_album_artist_stands_in_for_a_missing_artist_and_blank_values_are_no_tag()
    {
        var path = Write("a.mp3", Id3(3, Id3Frame("TIT2", 0, Encoding.Latin1.GetBytes("  ")), Id3Frame("TPE2", 0, Encoding.Latin1.GetBytes("Album Band"))));
        Assert.Equal(new TrackTags(null, "Album Band"), EmbeddedTags.Read(path));
    }

    [Fact]
    public void A_flac_file_gives_its_vorbis_comments_whatever_the_case_of_the_names()
    {
        byte[] Le(int n) => BitConverter.GetBytes(n);
        byte[] Comment(string s) => [.. Le(Encoding.UTF8.GetByteCount(s)), .. Encoding.UTF8.GetBytes(s)];
        var block = new byte[] { }.Concat(Le(3)).Concat("vnd"u8.ToArray()).Concat(Le(3)).Concat(Comment("title=Gentle Song")).Concat(Comment("ARTIST=Quiet Band")).Concat(Comment("album=x")).ToArray();
        var header = new byte[] { 0x84, (byte)(block.Length >> 16), (byte)(block.Length >> 8), (byte)block.Length }; // the last block, type 4
        var path = Write("a.flac", "fLaC"u8.ToArray(), header, block);
        Assert.Equal(new TrackTags("Gentle Song", "Quiet Band"), EmbeddedTags.Read(path));
    }

    [Fact]
    public void A_wav_file_gives_its_info_chunk()
    {
        byte[] Entry(string key, string value) { var v = Encoding.UTF8.GetBytes(value + "\0"); return [.. Encoding.ASCII.GetBytes(key), .. BitConverter.GetBytes(v.Length), .. v, .. (v.Length % 2 == 1 ? new byte[] { 0 } : [])]; }
        var info = Entry("INAM", "Wav Title").Concat(Entry("IART", "Wav Artist")).ToArray();
        var path = Write("a.wav", "RIFF"u8.ToArray(), BitConverter.GetBytes(100), "WAVE"u8.ToArray(),
            "LIST"u8.ToArray(), BitConverter.GetBytes(4 + info.Length), "INFO"u8.ToArray(), info, "data"u8.ToArray(), BitConverter.GetBytes(0));
        Assert.Equal(new TrackTags("Wav Title", "Wav Artist"), EmbeddedTags.Read(path));
    }

    [Fact]
    public void Anything_else_is_no_tags_and_never_throws()
    {
        Assert.Equal(TrackTags.Empty, EmbeddedTags.Read(Path.Combine(_temp.Path, "missing.mp3")));
        Assert.Equal(TrackTags.Empty, EmbeddedTags.Read(Write("a.txt", "just words"u8.ToArray())));
        Assert.Equal(TrackTags.Empty, EmbeddedTags.Read(Write("short.mp3", "ID3"u8.ToArray())));
        Assert.Equal(TrackTags.Empty, EmbeddedTags.Read(Write("lies.mp3", "ID3"u8.ToArray(), new byte[] { 3, 0, 0, 0x7F, 0x7F, 0x7F, 0x7F })));
        Assert.Equal(TrackTags.Empty, EmbeddedTags.Read(Write("trunc.flac", "fLaC"u8.ToArray(), new byte[] { 0x84, 0xFF, 0xFF, 0xFF, 1, 2 })));
    }
}
