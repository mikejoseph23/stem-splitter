using System.Buffers.Binary;
using StemSplitter.Core.Library;

namespace StemSplitter.Core.Tests;

public class WavExportTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private StemLibrary Complete(out string id, long samples = 2500, int chunk = 1000)
    {
        id = "t-1";
        var library = LibraryKit.Open(_temp.Combine("lib"));
        LibraryKit.MakeComplete(library, _temp.Path, id, samples, chunk, seed: 4);
        return library;
    }

    [Fact]
    public void The_wav_has_the_documented_header_and_interleaved_samples_straight_from_the_stems()
    {
        using var library = Complete(out var id);
        using var stream = new MemoryStream();
        library.WriteStemWav(id, "bass", stream, blockSamples: 700, ct: TestContext.Current.CancellationToken); // several blocks, the last one short
        var wav = stream.ToArray();

        Assert.Equal(library.StemWavSize(id, "bass"), wav.Length);
        Assert.Equal(44 + 2500 * 2 * 2, wav.Length);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal(36 + 2500 * 4, (int)BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(4)));
        Assert.Equal("WAVEfmt ", System.Text.Encoding.ASCII.GetString(wav, 8, 8));
        Assert.Equal(16u, BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(16)));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(20)));   // PCM
        Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(22)));   // channels
        Assert.Equal(44100u, BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(24)));
        Assert.Equal(44100u * 4, BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(28)));
        Assert.Equal(4, BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(32)));   // block align
        Assert.Equal(16, BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(34)));
        Assert.Equal("data", System.Text.Encoding.ASCII.GetString(wav, 36, 4));
        Assert.Equal(2500u * 4, BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(40)));

        foreach (int i in new[] { 0, 1, 699, 700, 1399, 2499 })
            for (int c = 0; c < 2; c++)
                Assert.Equal(Int16Pcm.ToInt16(LibraryKit.Value(4, 1, c, i)), BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(44 + (i * 2 + c) * 2)));
    }

    [Fact]
    public void Exporting_an_unfinished_track_fails_before_writing_anything()
    {
        using var library = LibraryKit.Open(_temp.Combine("lib"));
        library.CreateTrack(LibraryKit.Track("t-1", LibraryKit.WriteSource(_temp.Path, "a.bin", "a")));
        library.WriteChunk("t-1", 0, LibraryKit.Stems(2, 0, 1000, 1));
        using var stream = new MemoryStream();
        Assert.Throws<TrackIncompleteException>(() => library.WriteStemWav("t-1", "drums", stream, ct: TestContext.Current.CancellationToken));
        Assert.Equal(0, stream.Length);
        var destination = _temp.Combine("out.wav");
        Assert.Throws<TrackIncompleteException>(() => library.ExportStemWav("t-1", "drums", destination, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(destination));
        Assert.False(File.Exists(destination + ".tmp"));
    }

    [Fact]
    public void An_unknown_stem_is_an_error()
    {
        using var library = Complete(out var id);
        Assert.Throws<KeyNotFoundException>(() => library.StemWavSize(id, "kazoo"));
        Assert.Throws<KeyNotFoundException>(() => library.WriteStemWav(id, "kazoo", new MemoryStream(), ct: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Export_to_a_file_leaves_no_temp_file_and_touches_used()
    {
        using var library = Complete(out var id);
        var used = Path.Combine(_temp.Combine("lib"), id, "used");
        File.SetLastWriteTimeUtc(used, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var destination = _temp.Combine("drums.wav");
        library.ExportStemWav(id, "drums", destination, TestContext.Current.CancellationToken);
        Assert.Equal(library.StemWavSize(id, "drums"), new FileInfo(destination).Length);
        Assert.False(File.Exists(destination + ".tmp"));
        Assert.True(File.GetLastWriteTimeUtc(used) > DateTime.UtcNow.AddMinutes(-1));
    }

    [Fact]
    public void Stem_blocks_are_the_same_samples_as_floats_for_an_encoder()
    {
        using var library = Complete(out var id);
        var all = library.ReadStemBlocks(id, "drums", blockSamples: 1000).SelectMany(b => b.ToArray()).ToArray();
        Assert.Equal(2500 * 2, all.Length);
        Assert.Equal(Int16Pcm.ToFloat(Int16Pcm.ToInt16(LibraryKit.Value(4, 0, 1, 1234))), all[1234 * 2 + 1]);
    }
}
