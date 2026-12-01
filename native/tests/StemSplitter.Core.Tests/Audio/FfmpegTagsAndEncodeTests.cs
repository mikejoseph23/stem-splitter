using System.Buffers.Binary;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Tests;

/// <summary>Tags, track labels, file-name rules and the MP3 encoder, against a scripted ffmpeg.</summary>
public class FfmpegTagsAndEncodeTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly FakeFfmpegRunner _runner = new();

    public void Dispose() => _temp.Dispose();

    private FfmpegProbe Probe() => new(new FakeToolLocator(), _runner);

    [Fact]
    public void Tags_merge_format_and_stream_level_with_format_winning_and_keys_case_insensitive()
    {
        var tags = FfmpegProbe.ParseTags("""
            {"streams":[{"tags":{"TITLE":"Stream Title","ARTIST":"Stream Artist"}}],
             "format":{"tags":{"title":"  Format Title  ","Artist":"Format Artist"}}}
            """);
        Assert.Equal("Format Title", tags.Title);
        Assert.Equal("Format Artist", tags.Artist);
    }

    [Fact]
    public void Stream_tags_fill_in_what_the_format_lacks_and_album_artist_is_the_artist_fallback()
    {
        var tags = FfmpegProbe.ParseTags("""{"format":{"tags":{"title":"T"}},"streams":[{"tags":{"album_artist":"AA"}}]}""");
        Assert.Equal(new TrackTags("T", "AA"), tags);
        Assert.Equal("Real", FfmpegProbe.ParseTags("""{"format":{"tags":{"artist":"Real","album_artist":"AA"}}}""").Artist);
    }

    [Fact]
    public void Empty_blank_and_non_string_tags_are_dropped()
    {
        Assert.Equal(TrackTags.Empty, FfmpegProbe.ParseTags("""{"format":{"tags":{"title":"  ","artist":"","track":7}}}"""));
        Assert.Equal(TrackTags.Empty, FfmpegProbe.ParseTags("""{"format":{"tags":{"title":42}}}"""));
        Assert.Equal(TrackTags.Empty, FfmpegProbe.ParseTags("{}"));
        Assert.Equal(TrackTags.Empty, FfmpegProbe.ParseTags(""));
        Assert.Equal(TrackTags.Empty, FfmpegProbe.ParseTags("not json"));
        Assert.Equal(TrackTags.Empty, FfmpegProbe.ParseTags("[1,2]"));
    }

    [Theory]
    [InlineData("Song", "Band", "Band - Song")]
    [InlineData("Song", null, "Song")]
    [InlineData(null, "Band", "holiday")]      // an artist without a title is not enough
    [InlineData(null, null, "holiday")]
    public void Labels_prefer_artist_and_title_then_title_then_the_file_name_stem(string? title, string? artist, string expected) =>
        Assert.Equal(expected, FfmpegProbe.LabelFor(new TrackTags(title, artist), "holiday.m4a"));

    [Theory]
    [InlineData("holiday.m4a", "holiday")]
    [InlineData("Song.final.mp3", "Song.final")]
    [InlineData(".bashrc", ".bashrc")]
    [InlineData("noext", "noext")]
    [InlineData("/music/dir/a b.flac", "a b")]
    [InlineData("", "untitled")]
    public void Without_tags_the_label_is_the_file_name_without_its_extension(string filename, string expected) =>
        Assert.Equal(expected, FfmpegProbe.LabelFor(TrackTags.Empty, filename));

    [Theory]
    [InlineData("a.MP3", "a", ".MP3")]
    [InlineData("a.tar.gz", "a.tar", ".gz")]
    [InlineData(".hidden", ".hidden", "")]
    [InlineData("trailing.", "trailing.", "")]
    [InlineData("none", "none", "")]
    public void Stem_and_suffix_follow_python_path_rules(string name, string stem, string suffix)
    {
        Assert.Equal(stem, FileNames.Stem(name));
        Assert.Equal(suffix, FileNames.Suffix(name));
    }

    [Fact]
    public void Probing_asks_ffprobe_for_format_and_stream_tags_as_json()
    {
        var path = _temp.Combine("a.m4a");
        File.WriteAllText(path, "x");
        _runner.Probe = new(0, """{"format":{"tags":{"title":"T","artist":"A"}}}""", "");
        Assert.Equal("A - T", Probe().TrackLabel(path, "a.m4a", TestContext.Current.CancellationToken));
        Assert.Equal(new[] { "-v", "error", "-show_entries", "format_tags:stream_tags", "-of", "json", path }, _runner.Runs.Single().Arguments.ToArray());
    }

    [Fact]
    public void A_failing_or_missing_ffprobe_never_raises_and_falls_back_to_the_file_name()
    {
        _runner.Probe = new(1, "", "boom");
        Assert.Equal("holiday", Probe().TrackLabel("/x/holiday.m4a", "holiday.m4a", TestContext.Current.CancellationToken));

        var missing = new FfmpegProbe(FakeToolLocator.Missing("no ffmpeg"), _runner);
        Assert.Equal("holiday", missing.TrackLabel("/x/holiday.m4a", "holiday.m4a", TestContext.Current.CancellationToken));
        Assert.Equal(TrackTags.Empty, missing.ProbeTags("/x/holiday.m4a", TestContext.Current.CancellationToken));
    }

    // ----------------------------------------------------------------------------------------- mp3

    [Fact]
    public void Mp3_arguments_match_audio_py_plus_an_explicit_container()
    {
        Assert.Equal(new[]
        {
            "-nostdin", "-v", "error", "-y", "-f", "f32le", "-ar", "44100", "-ac", "2", "-i", "-",
            "-codec:a", "libmp3lame", "-b:a", "320k", "-f", "mp3", "/out/x.mp3.tmp",
        }, FfmpegEncoder.Mp3Arguments(2, 44100, "320k", "/out/x.mp3.tmp"));
    }

    [Fact]
    public void Encoding_pipes_clamped_interleaved_float32_and_renames_the_output_into_place()
    {
        var wav = new AudioBuffer(new[] { 0.5f, 2.0f, -0.25f, 0.75f, -3.0f, 1.0f }, 2, 3); // L: .5 2 -.25   R: .75 -3 1
        var destination = _temp.Combine("out.mp3");
        new FfmpegEncoder(new FakeToolLocator(), _runner).EncodeMp3(wav, destination, ct: TestContext.Current.CancellationToken);

        var sent = _runner.Stdin.ToArray();
        Assert.Equal(6 * 4, sent.Length);
        var floats = Enumerable.Range(0, 6).Select(i => BinaryPrimitives.ReadSingleLittleEndian(sent.AsSpan(i * 4, 4))).ToArray();
        Assert.Equal(new[] { 0.5f, 0.75f, 1.0f, -1.0f, -0.25f, 1.0f }, floats); // L R L R L R, clamped to [-1, 1]
        Assert.True(File.Exists(destination));
        Assert.Empty(Directory.GetFiles(_temp.Path, "*.tmp"));
        Assert.EndsWith(".tmp", _runner.Starts.Single().Arguments[^1]);
    }

    [Fact]
    public void A_failed_encode_reports_ffmpegs_last_line_and_leaves_no_file()
    {
        _runner.ExitCode = 1;
        _runner.ErrorLines = new[] { "Unknown encoder 'libmp3lame'" };
        var destination = _temp.Combine("out.mp3");
        var ex = Assert.Throws<AudioEncodeException>(() =>
            new FfmpegEncoder(new FakeToolLocator(), _runner).EncodeMp3(new AudioBuffer(2, 4), destination, ct: TestContext.Current.CancellationToken));
        Assert.Equal("could not encode out.mp3: Unknown encoder 'libmp3lame'", ex.Message);
        Assert.False(File.Exists(destination));
    }

    [Fact]
    public void A_build_without_the_mp3_encoder_is_named_when_the_error_line_was_missed()
    {
        _runner.ExitCode = 1;
        _runner.Diagnostic = new(0, " A....D libvorbis  Vorbis\n A....D aac  AAC\n", "");
        var ex = Assert.Throws<AudioEncodeException>(() =>
            new FfmpegEncoder(new FakeToolLocator(), _runner).EncodeMp3(new AudioBuffer(2, 4), _temp.Combine("out.mp3"), ct: TestContext.Current.CancellationToken));
        Assert.Contains("no MP3 encoder", ex.Message);
    }
}
