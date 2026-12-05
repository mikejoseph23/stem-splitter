using StemSplitter.Core.Audio;
using StemSplitter.Platform;
using StemSplitter.Tests;

namespace StemSplitter.Core.Tests;

/// <summary>
/// The built-in decoder against the user's <c>ffmpeg</c> on the same files: the same start (lag 0, so a library track does
/// not shift), the same length except for AAC (ffmpeg keeps the encoder's padding; the stored length and the end trim in the
/// library absorb that), and the same samples. Files are made with <c>afconvert</c> (macOS) or <c>ffmpeg</c>.
/// </summary>
[Slow]
public class BuiltInDecoderSlowTests
{
    private static readonly BuiltInAudioDecoder BuiltIn = new(BuiltInFixtures.Shim);
    private static readonly FfmpegDecoder Ffmpeg = new(FfmpegFixtures.Locator, new SystemProcessRunner());

    private static (AudioBuffer builtIn, AudioBuffer ffmpeg) Both(string path) =>
        (BuiltIn.Decode(path, TestContext.Current.CancellationToken), Ffmpeg.Decode(path, TestContext.Current.CancellationToken));

    /// <summary>Starts at the same sample, has the length the rule allows, and matches to at least <paramref name="minSnrDb"/>.</summary>
    private static void AssertSame(string path, double minSnrDb, int ffmpegLongerBy = 0)
    {
        Assert.SkipUnless(BuiltInFixtures.HasFfmpeg, "ffmpeg is not installed here");
        var (a, b) = Both(path);
        Assert.Equal(0, BuiltInFixtures.BestLag(b.Channel(0), a.Channel(0), 4000));
        Assert.InRange(b.Length - a.Length, ffmpegLongerBy == 0 ? -2 : 0, ffmpegLongerBy == 0 ? 2 : ffmpegLongerBy);
        Assert.True(BuiltInFixtures.SnrDb(b.Channel(0), a.Channel(0)) >= minSnrDb, $"{Path.GetFileName(path)}: left channel differs from ffmpeg");
        Assert.True(BuiltInFixtures.SnrDb(b.Channel(1), a.Channel(1)) >= minSnrDb, $"{Path.GetFileName(path)}: right channel differs from ffmpeg");
    }

    [Fact]
    public void Wav_at_44100_is_sample_for_sample_the_same() => AssertSame(BuiltInFixtures.Wav(), 120);

    [Fact]
    public void Wav_at_48000_and_mono_22050_match_to_resampler_accuracy()
    {
        AssertSame(BuiltInFixtures.Wav(48000), 25);
        AssertSame(BuiltInFixtures.Wav(22050, 1), 25);
    }

    [Fact]
    public void Flac_is_sample_for_sample_the_same()
    {
        Assert.SkipUnless(BuiltInFixtures.HasFfmpeg, "ffmpeg is not installed here");
        AssertSame(BuiltInFixtures.Ffmpeg("a.flac"), 120);
    }

    [Fact]
    public void Mp3_starts_at_the_same_sample_with_the_same_length()
    {
        Assert.SkipUnless(BuiltInFixtures.HasFfmpeg, "ffmpeg is not installed here");
        AssertSame(BuiltInFixtures.Ffmpeg("a.mp3", "-c:a", "libmp3lame", "-b:a", "192k"), 60);
    }

    [Fact]
    public void Aac_starts_at_the_same_sample_and_ffmpeg_keeps_only_the_encoders_tail_padding()
    {
        Assert.SkipUnless(BuiltInFixtures.HasFfmpeg, "ffmpeg is not installed here");
        Assert.SkipUnless(BuiltInFixtures.HasAfconvert, "afconvert is not available here");
        AssertSame(BuiltInFixtures.Afconvert("a.m4a", "-f", "m4af", "-d", "aac", "-b", "192000"), 60, ffmpegLongerBy: 2200);
        AssertSame(BuiltInFixtures.Ffmpeg("a-ff.m4a", "-c:a", "aac", "-b:a", "192k"), 20, ffmpegLongerBy: 2200);
    }

    [Fact]
    public void Alac_aiff_and_caf_are_sample_for_sample_the_same()
    {
        Assert.SkipUnless(BuiltInFixtures.HasFfmpeg, "ffmpeg is not installed here");
        Assert.SkipUnless(BuiltInFixtures.HasAfconvert, "afconvert is not available here");
        AssertSame(BuiltInFixtures.Afconvert("a-alac.m4a", "-f", "m4af", "-d", "alac"), 120);
        AssertSame(BuiltInFixtures.Afconvert("a.aiff", "-f", "AIFF", "-d", "BEI16"), 120);
        AssertSame(BuiltInFixtures.Afconvert("a.caf", "-f", "caff", "-d", "LEI16"), 120);
    }

    [Fact]
    public void Tags_in_an_mp3_an_m4a_and_a_flac_read_like_ffprobe_reads_them()
    {
        Assert.SkipUnless(BuiltInFixtures.HasFfmpeg, "ffmpeg is not installed here");
        var probe = new FfmpegProbe(FfmpegFixtures.Locator, new SystemProcessRunner());
        foreach (var (name, codec) in new[] { ("t.mp3", "libmp3lame"), ("t.flac", "flac"), ("t.m4a", "aac") })
        {
            var path = BuiltInFixtures.Ffmpeg(name, "-c:a", codec, "-metadata", "title=Tagged Title", "-metadata", "artist=Tagged Artist");
            var tags = BuiltInFixtures.Shim.ReadTags(path);
            Assert.Equal("Tagged Title", tags.Title);
            Assert.Equal("Tagged Artist", tags.Artist);
            Assert.Equal(tags, probe.ProbeTags(path, TestContext.Current.CancellationToken));
        }
    }
}
