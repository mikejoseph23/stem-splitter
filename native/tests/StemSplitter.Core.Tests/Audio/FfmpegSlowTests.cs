using System.Runtime.InteropServices;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Platform;
using StemSplitter.Platform;
using StemSplitter.Tests;

namespace StemSplitter.Core.Tests;

/// <summary>The decoder, tag reader and MP3 encoder against the real <c>ffmpeg</c> (fixtures are generated once and cached).</summary>
[Slow]
public class FfmpegSlowTests
{
    private readonly SystemProcessRunner _runner = new();

    private FfmpegDecoder Decoder() => new(FfmpegFixtures.Locator, _runner);

    private static float Peak(Span<float> samples)
    {
        float peak = 0;
        foreach (var v in samples) peak = Math.Max(peak, Math.Abs(v));
        return peak;
    }

    [Theory]
    [InlineData("stereo.wav", 0)]
    [InlineData("stereo.flac", 0)]
    [InlineData("rate48k.wav", 2)]   // resampled from 48 kHz: within a couple of samples
    [InlineData("stereo.mp3", 3000)] // encoder delay and padding
    public void Every_format_decodes_to_about_one_second_of_stereo_at_44100(string fixture, int tolerance)
    {
        var wav = Decoder().Decode(FfmpegFixtures.PathOf(fixture), TestContext.Current.CancellationToken);
        Assert.Equal(2, wav.Channels);
        Assert.InRange(wav.Length, 44100 - tolerance, 44100 + tolerance);
        Assert.NotEqual(0, Peak(wav.Channel(0)));
    }

    [Fact]
    public void The_two_channels_of_a_stereo_file_stay_distinct()
    {
        var wav = Decoder().Decode(FfmpegFixtures.PathOf("stereo.wav"), TestContext.Current.CancellationToken);
        Assert.False(wav.Channel(0).SequenceEqual(wav.Channel(1))); // 440 Hz left, 660 Hz right
    }

    [Fact]
    public void Mono_is_copied_to_both_sides_at_full_level_not_lowered_by_3_dB()
    {
        var wav = Decoder().Decode(FfmpegFixtures.PathOf("mono.wav"), TestContext.Current.CancellationToken);
        Assert.True(wav.Channel(0).SequenceEqual(wav.Channel(1)));
        // ffmpeg's sine source peaks at 1/8; a plain -ac 2 upmix would give 0.088
        Assert.InRange(Peak(wav.Channel(0)), 0.12f, 0.13f);
    }

    [Fact]
    public void A_file_that_is_not_audio_gives_the_documented_error()
    {
        var ex = Assert.Throws<AudioDecodeException>(() => Decoder().Decode(FfmpegFixtures.PathOf("notaudio.txt"), TestContext.Current.CancellationToken));
        Assert.StartsWith("could not decode notaudio.txt: ", ex.Message);
        Assert.True(ex.Message.Length > "could not decode notaudio.txt: ".Length + 5, ex.Message);
    }

    [Fact]
    public void Tags_title_and_artist_come_from_the_file()
    {
        var probe = new FfmpegProbe(FfmpegFixtures.Locator, _runner);
        var tags = probe.ProbeTags(FfmpegFixtures.PathOf("tagged.mp3"), TestContext.Current.CancellationToken);
        Assert.Equal(new TrackTags("Test Song", "Test Band"), tags);
        Assert.Equal("Test Band - Test Song", probe.TrackLabel(FfmpegFixtures.PathOf("tagged.mp3"), "tagged.mp3", TestContext.Current.CancellationToken));
        Assert.Equal("stereo", probe.TrackLabel(FfmpegFixtures.PathOf("stereo.wav"), "stereo.wav", TestContext.Current.CancellationToken));
        Assert.Equal(TrackTags.Empty, probe.ProbeTags(FfmpegFixtures.PathOf("notaudio.txt"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void An_mp3_export_decodes_back_to_the_same_length_and_level()
    {
        var source = Decoder().Decode(FfmpegFixtures.PathOf("stereo.wav"), TestContext.Current.CancellationToken);
        using var temp = new TempDir("stem-mp3");
        var destination = temp.Combine("export.mp3");
        new FfmpegEncoder(FfmpegFixtures.Locator, _runner).EncodeMp3(source, destination, ct: TestContext.Current.CancellationToken);

        Assert.True(new FileInfo(destination).Length > 1000);
        Assert.Empty(Directory.GetFiles(temp.Path, "*.tmp"));
        var back = Decoder().Decode(destination, TestContext.Current.CancellationToken);
        Assert.InRange(back.Length, source.Length - 3000, source.Length + 3000);
        Assert.InRange(Peak(back.Channel(0)), Peak(source.Channel(0)) * 0.9f, Peak(source.Channel(0)) * 1.1f);
    }

    [Fact]
    public void Encoding_to_an_unwritable_place_fails_with_a_readable_error_and_no_file()
    {
        var source = new AudioBuffer(2, 4410);
        var destination = Path.Combine(Path.GetTempPath(), "stem-no-such-folder-" + Guid.NewGuid().ToString("N"), "out.mp3");
        var ex = Assert.Throws<AudioEncodeException>(() => new FfmpegEncoder(FfmpegFixtures.Locator, _runner).EncodeMp3(source, destination, ct: TestContext.Current.CancellationToken));
        Assert.StartsWith("could not encode out.mp3: ", ex.Message);
        Assert.False(File.Exists(destination));
    }

    [Fact]
    public void Library_export_streams_a_stem_to_mp3()
    {
        using var temp = new TempDir("stem-mp3lib");
        using var library = LibraryKit.Open(temp.Combine("lib"));
        LibraryKit.MakeComplete(library, temp.Path, "t-1", samples: 44100, chunk: 20000);
        var destination = temp.Combine("drums.mp3");
        new FfmpegEncoder(FfmpegFixtures.Locator, _runner).EncodeMp3(library.ReadStemBlocks("t-1", "drums"), 2, 44100, destination, ct: TestContext.Current.CancellationToken);
        Assert.InRange(Decoder().Decode(destination, TestContext.Current.CancellationToken).Length, 44100 - 3000, 44100 + 3000);
    }
}
