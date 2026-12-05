using StemSplitter.Core.Audio;

namespace StemSplitter.Core.Tests;

/// <summary>
/// The real operating-system decoder behind <c>libstemaudio</c> (Apple's on macOS, Media Foundation on Windows, miniaudio on
/// Linux), on files these tests write themselves, so they run on every lane. WAV and FLAC are read by all three.
/// </summary>
public class ShimDecoderTests
{
    private static BuiltInAudioDecoder Decoder => new(BuiltInFixtures.Shim);

    private static short[] Ramp(int frames, int channels)
    {
        var data = new short[frames * channels];
        for (int i = 0; i < frames; i++)
            for (int c = 0; c < channels; c++) data[i * channels + c] = (short)(Math.Sin(i * 0.01 * (c + 1)) * 12000 + (i % 7) * 100);
        return data;
    }

    [Fact]
    public void This_computer_has_a_built_in_decoder_that_reads_wav_and_flac()
    {
        var shim = BuiltInFixtures.Shim;
        Assert.True(shim.Availability.Supported, shim.Availability.Reason);
        Assert.Contains(".wav", shim.Extensions);
        Assert.Contains(".flac", shim.Extensions);
        Assert.Contains(".mp3", shim.Extensions);
        Assert.NotEmpty(shim.Formats);
    }

    [Fact]
    public void A_stereo_wav_decodes_to_exactly_its_samples()
    {
        var pcm = Ramp(30_000, 2);
        var path = BuiltInFixtures.WriteWavFile("exact-stereo.wav", pcm, 44100, 2);
        var audio = Decoder.Decode(path, TestContext.Current.CancellationToken);

        Assert.Equal(30_000, audio.Length);
        Assert.Equal(2, audio.Channels);
        for (int i = 0; i < 30_000; i += 13)
        {
            Assert.Equal(pcm[2 * i] / 32768f, audio.Channel(0)[i]);
            Assert.Equal(pcm[2 * i + 1] / 32768f, audio.Channel(1)[i]);
        }
    }

    [Fact]
    public void A_mono_wav_gives_the_same_samples_on_both_sides()
    {
        var pcm = Ramp(20_000, 1);
        var audio = Decoder.Decode(BuiltInFixtures.WriteWavFile("exact-mono.wav", pcm, 44100, 1), TestContext.Current.CancellationToken);

        Assert.Equal(20_000, audio.Length);
        Assert.True(audio.Channel(0).SequenceEqual(audio.Channel(1)));
        Assert.Equal(pcm[777] / 32768f, audio.Channel(0)[777]);
    }

    [Theory]
    [InlineData(48000)]
    [InlineData(22050)]
    public void A_wav_at_another_rate_comes_out_at_44100_with_the_matching_length(int rate)
    {
        var pcm = Ramp(rate, 2); // one second
        var audio = Decoder.Decode(BuiltInFixtures.WriteWavFile($"rate-{rate}.wav", pcm, rate, 2), TestContext.Current.CancellationToken);
        Assert.InRange(audio.Length, 44100 - 2, 44100 + 2);
    }

    [Fact]
    public void A_flac_file_decodes_to_exactly_its_samples()
    {
        var pcm = Ramp(10_000, 2); // two full blocks and a short one
        var path = BuiltInFixtures.WriteFlac("exact.flac", pcm);
        var audio = Decoder.Decode(path, TestContext.Current.CancellationToken);

        Assert.Equal(10_000, audio.Length);
        for (int i = 0; i < 10_000; i += 11)
        {
            Assert.Equal(pcm[2 * i] / 32768f, audio.Channel(0)[i]);
            Assert.Equal(pcm[2 * i + 1] / 32768f, audio.Channel(1)[i]);
        }
    }

    [Fact]
    public void A_file_that_is_not_audio_is_refused_with_a_decode_error_naming_it()
    {
        var path = Path.Combine(BuiltInFixtures.Scratch(), "not-audio.mp3");
        File.WriteAllText(path, "this is a letter, not a song");
        var ex = Assert.Throws<AudioDecodeException>(() => Decoder.Decode(path, TestContext.Current.CancellationToken));
        Assert.StartsWith("could not decode not-audio.mp3: ", ex.Message);

        var truncated = Path.Combine(BuiltInFixtures.Scratch(), "empty.wav");
        File.WriteAllBytes(truncated, []);
        Assert.Throws<AudioDecodeException>(() => Decoder.Decode(truncated, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void A_wav_info_chunk_gives_the_title_and_artist()
    {
        var path = BuiltInFixtures.WriteWavFile("tagged.wav", Ramp(2000, 2), 44100, 2, title: "Plain Title", artist: "Plain Artist");
        var tags = BuiltInFixtures.Shim.ReadTags(path);
        Assert.Equal("Plain Title", tags.Title);
        Assert.Equal("Plain Artist", tags.Artist);

        Assert.Equal(TrackTags.Empty, BuiltInFixtures.Shim.ReadTags(Path.Combine(BuiltInFixtures.Scratch(), "nope.wav")));
    }
}
