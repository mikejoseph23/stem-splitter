using StemSplitter.Core.Audio;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Tests;

/// <summary>The trim for Media Foundation's output, read from the encoder's own header, on the two checked-in one-second files.</summary>
public class GaplessInfoTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Audio", "Fixtures", name);

    [Fact]
    public void An_mp3_with_a_lame_header_says_where_the_audio_starts_and_how_long_it_is()
    {
        var trim = GaplessInfo.Mp3(Fixture("one-second.mp3"));
        Assert.Equal(44100, trim.KeepFrames);          // the length of the source, as ffmpeg reports it
        Assert.Equal(1152 - 528 + 576 + 528 + 1, trim.SkipFrames); // the silent Xing frame, minus the delay MF drops, plus encoder delay and decoder delay
    }

    [Fact]
    public void An_m4a_skips_the_encoders_priming_from_its_edit_list_and_keeps_the_tail()
    {
        var trim = GaplessInfo.M4a(Fixture("one-second.m4a"), 44100);
        Assert.Equal(2112, trim.SkipFrames);
        Assert.Null(trim.KeepFrames);
    }

    [Fact]
    public void A_file_with_no_header_a_missing_file_or_the_wrong_kind_of_file_is_not_trimmed()
    {
        var plain = Path.Combine(Path.GetTempPath(), "gapless-plain-" + Environment.ProcessId + ".mp3");
        File.WriteAllBytes(plain, [0xFF, 0xFB, 0x90, 0x00, .. new byte[600]]);
        try
        {
            Assert.Equal(Trim.None, GaplessInfo.Mp3(plain));
            Assert.Equal(Trim.None, GaplessInfo.M4a(plain, 44100));
        }
        finally { File.Delete(plain); }
        Assert.Equal(Trim.None, GaplessInfo.Mp3(Path.Combine(Path.GetTempPath(), "does-not-exist.mp3")));
        Assert.Equal(Trim.None, GaplessInfo.M4a(Path.Combine(Path.GetTempPath(), "does-not-exist.m4a"), 44100));
    }

    private sealed class CountingReader(int total) : IPcmReader
    {
        private int _at;
        public int SampleRate => 44100;
        public int Channels => 2;
        public int Read(Span<float> interleaved)
        {
            int frames = Math.Min(interleaved.Length / 2, total - _at);
            for (int i = 0; i < frames; i++) { interleaved[2 * i] = _at + i; interleaved[2 * i + 1] = -(_at + i); }
            _at += frames;
            return frames;
        }
        public void Dispose() { }
    }

    private static List<float> ReadAll(IPcmReader reader, int block)
    {
        var all = new List<float>();
        var buffer = new float[block * 2];
        int got;
        while ((got = reader.Read(buffer)) > 0) for (int i = 0; i < got; i++) all.Add(buffer[2 * i]);
        return all;
    }

    [Theory]
    [InlineData(7)]
    [InlineData(100)]
    [InlineData(5000)]
    public void The_trimmed_reader_drops_the_start_and_stops_after_the_kept_length_whatever_the_block_size(int block)
    {
        var read = ReadAll(new TrimmedPcmReader(new CountingReader(1000), new Trim(130, 600)), block);
        Assert.Equal(600, read.Count);
        Assert.Equal(130, read[0]);
        Assert.Equal(729, read[^1]);

        var tailLeft = ReadAll(new TrimmedPcmReader(new CountingReader(1000), new Trim(950, null)), block);
        Assert.Equal(50, tailLeft.Count);
        Assert.Empty(ReadAll(new TrimmedPcmReader(new CountingReader(100), new Trim(500, null)), block)); // skipping past the end is an empty file
    }
}
