using StemSplitter.Core.Audio;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Tests;

/// <summary>An ffmpeg stand-in that returns silence, or fails, and counts its uses.</summary>
internal sealed class ScriptedFfmpegDecoder : IAudioDecoder
{
    public int Calls { get; private set; }
    public bool Fails { get; init; }

    public AudioBuffer Decode(string path, CancellationToken ct = default)
    {
        Calls++;
        if (Fails) throw new AudioDecodeException($"could not decode {Path.GetFileName(path)}: ffmpeg could not read it");
        return new AudioBuffer(2, 2000);
    }

    public DecodeResult DecodeFor(string path, DecoderKind? require, CancellationToken ct = default) => new(Decode(path, ct), DecoderKind.Ffmpeg);
}

/// <summary>The decoder setting: Automatic, Built-in only and ffmpeg only, and what each does when a decoder cannot open the file.</summary>
public class ConfiguredAudioDecoderTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private string File_(string name)
    {
        var path = Path.Combine(_temp.Path, name);
        File.WriteAllText(path, "x");
        return path;
    }

    private sealed class Rig
    {
        public DecoderMode Mode { get; set; } = DecoderMode.Auto;
        public FakePlatformDecoder Platform { get; init; } = new() { Interleaved = new float[4000] };
        public ScriptedFfmpegDecoder Ffmpeg { get; init; } = new();
        public IToolLocator Tools { get; init; } = new FakeToolLocator();

        public ConfiguredAudioDecoder Decoder => new(() => Mode, new BuiltInAudioDecoder(Platform), Ffmpeg, Tools, Platform);
    }

    private static readonly FakeToolLocator NoFfmpeg = FakeToolLocator.Missing("ffmpeg was not found.");

    [Fact]
    public void Automatic_uses_the_built_in_decoder_and_never_starts_ffmpeg_when_it_can_open_the_file()
    {
        var rig = new Rig();
        var result = rig.Decoder.DecodeFor(File_("a.mp3"), null, TestContext.Current.CancellationToken);
        Assert.Equal(DecoderKind.BuiltIn, result.Kind);
        Assert.Equal(0, rig.Ffmpeg.Calls);
        Assert.Equal(1, rig.Platform.Opened);
    }

    [Fact]
    public void Automatic_falls_back_to_ffmpeg_when_the_built_in_decoder_cannot_open_the_file_and_ffmpeg_is_installed()
    {
        var rig = new Rig { Platform = new FakePlatformDecoder { Fails = true } };
        var result = rig.Decoder.DecodeFor(File_("a.ogg"), null, TestContext.Current.CancellationToken);
        Assert.Equal(DecoderKind.Ffmpeg, result.Kind);
        Assert.Equal(1, rig.Platform.Opened);
        Assert.Equal(1, rig.Ffmpeg.Calls);
    }

    [Fact]
    public void Automatic_with_no_built_in_decoder_on_this_computer_goes_straight_to_ffmpeg()
    {
        var rig = new Rig { Platform = new FakePlatformDecoder { Availability = Capability.No("none here") } };
        Assert.Equal(DecoderKind.Ffmpeg, rig.Decoder.DecodeFor(File_("a.mp3"), null, TestContext.Current.CancellationToken).Kind);
    }

    [Fact]
    public void Automatic_with_ffmpeg_installed_reports_ffmpegs_own_error_when_it_cannot_read_the_file_either()
    {
        var rig = new Rig { Platform = new FakePlatformDecoder { Fails = true }, Ffmpeg = new ScriptedFfmpegDecoder { Fails = true } };
        var ex = Assert.Throws<AudioDecodeException>(() => rig.Decoder.Decode(File_("a.ogg"), TestContext.Current.CancellationToken));
        Assert.Contains("ffmpeg could not read it", ex.Message);
    }

    [Theory]
    [InlineData("a.ogg", "OGG")]
    [InlineData("song.opus", "OPUS")]
    [InlineData("track.wma", "WMA")]
    public void Automatic_with_no_ffmpeg_asks_for_it_when_the_format_is_one_the_built_in_decoder_does_not_read(string name, string label)
    {
        var rig = new Rig { Platform = new FakePlatformDecoder { Fails = true }, Tools = NoFfmpeg };
        var ex = Assert.Throws<FfmpegNotFoundException>(() => rig.Decoder.Decode(File_(name), TestContext.Current.CancellationToken));
        Assert.Contains(label + " files need", ex.Message.Replace("Opening ", "") + " need");
        Assert.Contains("ffmpeg", ex.Message);
        Assert.Equal(0, rig.Ffmpeg.Calls);
    }

    [Fact]
    public void Automatic_with_no_ffmpeg_keeps_the_decoders_own_error_for_a_damaged_file_of_a_format_it_reads_and_for_something_that_is_not_audio()
    {
        var rig = new Rig { Platform = new FakePlatformDecoder { Fails = true }, Tools = NoFfmpeg };
        Assert.Throws<AudioDecodeException>(() => rig.Decoder.Decode(File_("damaged.mp3"), TestContext.Current.CancellationToken)); // an MP3 it reads, so it is the file
        Assert.Throws<AudioDecodeException>(() => rig.Decoder.Decode(File_("notes.txt"), TestContext.Current.CancellationToken));   // not audio at all
    }

    [Fact]
    public void Built_in_only_never_uses_ffmpeg_and_says_which_setting_opens_other_formats()
    {
        var rig = new Rig { Mode = DecoderMode.BuiltIn, Platform = new FakePlatformDecoder { Fails = true } };
        var ex = Assert.Throws<AudioDecodeException>(() => rig.Decoder.Decode(File_("a.ogg"), TestContext.Current.CancellationToken));
        Assert.Contains("OGG", ex.Message);
        Assert.Contains("Automatic", ex.Message);
        Assert.Equal(0, rig.Ffmpeg.Calls);

        var good = new Rig { Mode = DecoderMode.BuiltIn };
        Assert.Equal(DecoderKind.BuiltIn, good.Decoder.DecodeFor(File_("a.mp3"), null, TestContext.Current.CancellationToken).Kind);
        Assert.Equal(0, good.Ffmpeg.Calls);
    }

    [Fact]
    public void Ffmpeg_only_never_uses_the_built_in_decoder()
    {
        var rig = new Rig { Mode = DecoderMode.Ffmpeg };
        Assert.Equal(DecoderKind.Ffmpeg, rig.Decoder.DecodeFor(File_("a.mp3"), null, TestContext.Current.CancellationToken).Kind);
        Assert.Equal(0, rig.Platform.Opened);
    }

    [Fact]
    public void A_decoder_a_caller_requires_is_used_whatever_the_setting_says()
    {
        var rig = new Rig { Mode = DecoderMode.Ffmpeg };
        Assert.Equal(DecoderKind.BuiltIn, rig.Decoder.DecodeFor(File_("a.mp3"), DecoderKind.BuiltIn, TestContext.Current.CancellationToken).Kind);
        rig.Mode = DecoderMode.BuiltIn;
        Assert.Equal(DecoderKind.Ffmpeg, rig.Decoder.DecodeFor(File_("a.mp3"), DecoderKind.Ffmpeg, TestContext.Current.CancellationToken).Kind);
    }

    [Fact]
    public void A_required_ffmpeg_that_is_not_installed_does_not_fall_back_to_the_built_in_decoder()
    {
        // The real ffmpeg decoder is what refuses; the selector must not quietly decode with the other one.
        var tools = NoFfmpeg;
        var platform = new FakePlatformDecoder { Interleaved = new float[4000] };
        var ffmpeg = new FfmpegDecoder(tools, new FakeFfmpegRunner());
        var decoder = new ConfiguredAudioDecoder(() => DecoderMode.BuiltIn, new BuiltInAudioDecoder(platform), ffmpeg, tools, platform);

        Assert.Throws<FfmpegNotFoundException>(() => decoder.DecodeFor(File_("a.mp3"), DecoderKind.Ffmpeg, TestContext.Current.CancellationToken));
        Assert.Equal(0, platform.Opened);
    }

    [Fact]
    public void The_setting_is_read_at_every_decode()
    {
        var rig = new Rig();
        var decoder = rig.Decoder;
        var path = File_("a.mp3");
        Assert.Equal(DecoderKind.BuiltIn, decoder.DecodeFor(path, null, TestContext.Current.CancellationToken).Kind);
        rig.Mode = DecoderMode.Ffmpeg;
        Assert.Equal(DecoderKind.Ffmpeg, decoder.DecodeFor(path, null, TestContext.Current.CancellationToken).Kind);
    }

    [Fact]
    public void Tags_come_from_the_built_in_decoder_and_ffprobe_only_fills_in_when_it_found_none_in_Automatic()
    {
        var probe = new FfmpegProbe(new FakeToolLocator(), new FakeFfmpegRunner { Probe = new ProcessResult(0, """{"format":{"tags":{"title":"From ffprobe","artist":"Probe Band"}}}""", "") });
        var tools = new FakeToolLocator();
        var withTags = new FakePlatformDecoder { Tags = new TrackTags("Built In", "Native Band") };

        var auto = new TrackTagReader(() => DecoderMode.Auto, withTags, probe, tools);
        Assert.Equal("Native Band - Built In", auto.TrackLabel("/m/a.mp3", "a.mp3", TestContext.Current.CancellationToken));

        var autoEmpty = new TrackTagReader(() => DecoderMode.Auto, new FakePlatformDecoder(), probe, tools);
        Assert.Equal("Probe Band - From ffprobe", autoEmpty.TrackLabel("/m/a.ogg", "a.ogg", TestContext.Current.CancellationToken));

        var builtInOnly = new TrackTagReader(() => DecoderMode.BuiltIn, new FakePlatformDecoder(), probe, tools);
        Assert.Equal("a", builtInOnly.TrackLabel("/m/a.ogg", "a.ogg", TestContext.Current.CancellationToken)); // never ffprobe

        var ffmpegOnly = new TrackTagReader(() => DecoderMode.Ffmpeg, withTags, probe, tools);
        Assert.Equal("Probe Band - From ffprobe", ffmpegOnly.TrackLabel("/m/a.mp3", "a.mp3", TestContext.Current.CancellationToken));

        var noTools = new TrackTagReader(() => DecoderMode.Auto, new FakePlatformDecoder(), probe, FakeToolLocator.Missing("none"));
        Assert.Equal("a", noTools.TrackLabel("/m/a.mp3", "a.mp3", TestContext.Current.CancellationToken));
    }
}
