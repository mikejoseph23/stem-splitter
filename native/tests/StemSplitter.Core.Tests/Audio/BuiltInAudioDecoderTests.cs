using StemSplitter.Core.Audio;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Tests;

/// <summary>A platform decoder that serves a scripted signal (or refuses), so the selection and conversion code is tested with no OS decoder.</summary>
internal sealed class FakePlatformDecoder : IPlatformDecoder
{
    public Capability Availability { get; init; } = Capability.Yes;
    public string Formats => "MP3 and WAV";
    public IReadOnlySet<string> Extensions { get; init; } = new HashSet<string> { ".mp3", ".wav" };
    public int Rate { get; init; } = 44100;
    public int ChannelCount { get; init; } = 2;
    public float[] Interleaved { get; init; } = [];
    public bool Fails { get; init; }
    public TrackTags Tags { get; init; } = TrackTags.Empty;
    public int Opened { get; private set; }

    public IPcmReader Open(string path)
    {
        Opened++;
        if (Fails) throw new AudioDecodeException("the file is not audio this computer can read");
        return new Reader(this);
    }

    public TrackTags ReadTags(string path) => Tags;

    private sealed class Reader(FakePlatformDecoder owner) : IPcmReader
    {
        private int _at;
        public int SampleRate => owner.Rate;
        public int Channels => owner.ChannelCount;

        public int Read(Span<float> interleaved)
        {
            int frames = Math.Min(interleaved.Length / Channels, (owner.Interleaved.Length - _at) / Channels);
            owner.Interleaved.AsSpan(_at, frames * Channels).CopyTo(interleaved);
            _at += frames * Channels;
            return frames;
        }

        public void Dispose() { }
    }
}

/// <summary>What the built-in decoder does to the operating system's samples: the output is always 44.1 kHz stereo.</summary>
public class BuiltInAudioDecoderTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private string File_(string name = "song.wav")
    {
        var path = Path.Combine(_temp.Path, name);
        File.WriteAllText(path, "not read: the fake decoder serves the samples");
        return path;
    }

    private static float[] Sine(double hz, int rate, int frames, int channels, double phase = 0)
    {
        var data = new float[frames * channels];
        for (int i = 0; i < frames; i++)
            for (int c = 0; c < channels; c++) data[i * channels + c] = (float)(0.5 * Math.Sin(2 * Math.PI * hz * (c + 1) * i / rate + phase));
        return data;
    }

    [Fact]
    public void Stereo_at_44100_passes_through_untouched()
    {
        var signal = Sine(440, 44100, 5000, 2);
        var result = new BuiltInAudioDecoder(new FakePlatformDecoder { Interleaved = signal }).Decode(File_(), TestContext.Current.CancellationToken);

        Assert.Equal(2, result.Channels);
        Assert.Equal(5000, result.Length);
        for (int i = 0; i < 5000; i += 97)
        {
            Assert.Equal(signal[2 * i], result.Channel(0)[i]);
            Assert.Equal(signal[2 * i + 1], result.Channel(1)[i]);
        }
    }

    [Fact]
    public void Mono_is_copied_to_both_sides_at_full_level()
    {
        var signal = Sine(440, 44100, 3000, 1);
        var result = new BuiltInAudioDecoder(new FakePlatformDecoder { ChannelCount = 1, Interleaved = signal }).Decode(File_(), TestContext.Current.CancellationToken);

        Assert.True(result.Channel(0).SequenceEqual(result.Channel(1)));
        Assert.Equal(signal[1234], result.Channel(0)[1234]); // not lowered by 3 dB
    }

    [Theory]
    [InlineData(48000, 2)]
    [InlineData(22050, 1)]
    [InlineData(96000, 2)]
    public void Another_sample_rate_is_resampled_to_44100_with_the_same_length_and_phase(int rate, int channels)
    {
        int frames = rate; // one second
        var signal = Sine(1000, rate, frames, channels);
        var result = new BuiltInAudioDecoder(new FakePlatformDecoder { Rate = rate, ChannelCount = channels, Interleaved = signal }).Decode(File_(), TestContext.Current.CancellationToken);

        Assert.Equal(44100, result.Length);
        // The result is the same sine at 44.1 kHz (zero phase), away from the two ends where the filter has no input.
        double error = 0, power = 0;
        var left = result.Channel(0);
        for (int i = 2000; i < 42000; i++)
        {
            double expected = 0.5 * Math.Sin(2 * Math.PI * 1000 * i / 44100.0);
            error += (left[i] - expected) * (left[i] - expected);
            power += expected * expected;
        }
        Assert.True(10 * Math.Log10(power / error) > 60, "the resampled sine is within -60 dB of the true one");
        if (channels == 1) Assert.True(result.Channel(0).SequenceEqual(result.Channel(1)));
    }

    [Fact]
    public void A_file_with_more_than_two_channels_is_refused_so_the_caller_can_use_ffmpeg()
    {
        var decoder = new BuiltInAudioDecoder(new FakePlatformDecoder { ChannelCount = 6, Interleaved = new float[600] });
        var ex = Assert.Throws<AudioDecodeException>(() => decoder.Decode(File_(), TestContext.Current.CancellationToken));
        Assert.StartsWith("could not decode song.wav: ", ex.Message);
        Assert.Contains("6", ex.Message);
    }

    [Fact]
    public void A_file_with_no_audio_and_a_failing_open_are_decode_errors_naming_the_file()
    {
        var empty = new BuiltInAudioDecoder(new FakePlatformDecoder());
        Assert.StartsWith("could not decode song.wav: no audio", Assert.Throws<AudioDecodeException>(() => empty.Decode(File_(), TestContext.Current.CancellationToken)).Message);

        var broken = new BuiltInAudioDecoder(new FakePlatformDecoder { Fails = true });
        Assert.StartsWith("could not decode song.wav: ", Assert.Throws<AudioDecodeException>(() => broken.Decode(File_(), TestContext.Current.CancellationToken)).Message);

        var none = new BuiltInAudioDecoder(new UnsupportedPlatformDecoder("This computer has no built-in decoder."));
        Assert.Contains("no built-in decoder", Assert.Throws<AudioDecodeException>(() => none.Decode(File_(), TestContext.Current.CancellationToken)).Message);
    }

    [Fact]
    public void A_missing_file_is_a_file_not_found()
    {
        var decoder = new BuiltInAudioDecoder(new FakePlatformDecoder());
        Assert.Throws<FileNotFoundException>(() => decoder.Decode(Path.Combine(_temp.Path, "nope.wav"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Cancelling_stops_a_decode()
    {
        var decoder = new BuiltInAudioDecoder(new FakePlatformDecoder { Interleaved = Sine(440, 44100, 10000, 2) });
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => decoder.Decode(File_(), cts.Token));
    }
}
