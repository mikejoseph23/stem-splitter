using System.Buffers.Binary;
using StemSplitter.Core.Audio;

namespace StemSplitter.Core.Tests;

/// <summary>The decoder against a scripted ffmpeg: exact arguments, streaming, and every documented error.</summary>
public class FfmpegDecoderTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly FakeFfmpegRunner _runner = new();

    public void Dispose() => _temp.Dispose();

    private string Input(string name = "song.m4a")
    {
        var path = _temp.Combine(name);
        File.WriteAllText(path, "not really audio");
        return path;
    }

    private FfmpegDecoder Decoder(FakeToolLocator? tools = null) => new(tools ?? new FakeToolLocator(), _runner);

    private static byte[] Frames(int frames, Func<int, int, float> sample)
    {
        var bytes = new byte[frames * 8];
        for (int i = 0; i < frames; i++)
            for (int c = 0; c < 2; c++)
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 8 + c * 4, 4), sample(i, c));
        return bytes;
    }

    private string[] StartedArguments() => _runner.Starts.Single().Arguments.ToArray();

    [Fact]
    public void Stereo_input_is_decoded_with_the_exact_arguments_of_audio_py()
    {
        var path = Input();
        _runner.Probe = new(0, "2\n", "");
        _runner.Output = Frames(10, (i, c) => i);
        Decoder().Decode(path, TestContext.Current.CancellationToken);

        Assert.Equal(new[]
        {
            "-nostdin", "-v", "error", "-i", path, "-map", "0:a:0", "-vn", "-sn", "-dn",
            "-ac", "2",
            "-f", "f32le", "-acodec", "pcm_f32le", "-ar", "44100", "-",
        }, StartedArguments());
        Assert.Equal("/fake/bin/ffmpeg", _runner.Starts.Single().FileName);
        Assert.Equal(new[] { "-v", "error", "-select_streams", "a:0", "-show_entries", "stream=channels", "-of", "csv=p=0", path }, _runner.Runs.Single().Arguments.ToArray());
    }

    [Fact]
    public void Mono_input_is_copied_to_both_sides_with_an_explicit_pan()
    {
        _runner.Probe = new(0, "1\n", "");
        _runner.Output = Frames(4, (i, c) => 0.5f);
        var path = Input();
        Decoder().Decode(path, TestContext.Current.CancellationToken);
        var args = StartedArguments();
        Assert.Equal(new[] { "-af", "pan=stereo|c0=c0|c1=c0" }, args.Skip(Array.IndexOf(args, "-dn") + 1).Take(2));
        Assert.DoesNotContain("-ac", args);
    }

    [Theory]
    [InlineData("6\n")]
    [InlineData("2,extra\n")]
    [InlineData("  4 \n")]
    public void Anything_but_mono_is_downmixed_by_ffmpeg_and_only_the_first_token_counts(string probe)
    {
        _runner.Probe = new(0, probe, "");
        _runner.Output = Frames(4, (i, c) => 0.5f);
        Decoder().Decode(Input(), TestContext.Current.CancellationToken);
        var args = StartedArguments();
        Assert.Equal(new[] { "-ac", "2" }, args.Skip(Array.IndexOf(args, "-dn") + 1).Take(2));
    }

    [Fact]
    public void Output_is_streamed_into_planar_float32_across_awkward_reads_and_blocks()
    {
        const int frames = 600_000; // more than two internal blocks
        _runner.Probe = new(0, "2\n", "");
        _runner.Output = Frames(frames, (i, c) => i * 0.25f + c);
        _runner.ReadSize = 70_001; // not a multiple of the 8-byte frame
        var wav = Decoder().Decode(Input(), TestContext.Current.CancellationToken);

        Assert.Equal(2, wav.Channels);
        Assert.Equal(frames, wav.Length);
        foreach (int i in new[] { 0, 1, 262_143, 262_144, 262_145, 524_287, 524_288, frames - 1 })
        {
            Assert.Equal(i * 0.25f, wav.Channel(0)[i]);
            Assert.Equal(i * 0.25f + 1, wav.Channel(1)[i]);
        }
    }

    [Fact]
    public void Trailing_bytes_that_do_not_make_a_whole_frame_are_dropped()
    {
        _runner.Output = Frames(5, (i, c) => i).Concat(new byte[] { 1, 2, 3, 4, 5 }).ToArray();
        var wav = Decoder().Decode(Input(), TestContext.Current.CancellationToken);
        Assert.Equal(5, wav.Length);
    }

    [Fact]
    public void A_missing_file_is_a_file_not_found()
    {
        Assert.Throws<FileNotFoundException>(() => Decoder().Decode(_temp.Combine("gone.wav"), TestContext.Current.CancellationToken));
        Assert.Empty(_runner.Starts);
    }

    [Fact]
    public void A_missing_ffmpeg_gives_the_install_guidance()
    {
        var guidance = "ffmpeg was not found. Install it with \"brew install ffmpeg\", or set STEM_FFMPEG to its path.";
        var ex = Assert.Throws<FfmpegNotFoundException>(() => Decoder(FakeToolLocator.Missing(guidance)).Decode(Input(), TestContext.Current.CancellationToken));
        Assert.Equal(guidance, ex.Message);
    }

    [Fact]
    public void A_failed_probe_reports_the_last_line_of_its_error_output()
    {
        _runner.Probe = new(1, "", "first line\n\nInvalid data found when processing input\n");
        var ex = Assert.Throws<AudioDecodeException>(() => Decoder().Decode(Input("notes.txt"), TestContext.Current.CancellationToken));
        Assert.Equal("could not decode notes.txt: Invalid data found when processing input", ex.Message);
        Assert.Empty(_runner.Starts);
    }

    [Fact]
    public void An_empty_probe_means_no_audio_stream()
    {
        _runner.Probe = new(0, "\n", "");
        var ex = Assert.Throws<AudioDecodeException>(() => Decoder().Decode(Input("movie.mp4"), TestContext.Current.CancellationToken));
        Assert.Equal("could not decode movie.mp4: no audio stream in file", ex.Message);
    }

    [Fact]
    public void A_non_numeric_probe_is_an_error()
    {
        _runner.Probe = new(0, "n/a\n", "");
        var ex = Assert.Throws<AudioDecodeException>(() => Decoder().Decode(Input("x.wav"), TestContext.Current.CancellationToken));
        Assert.Equal("could not decode x.wav: unexpected ffprobe output 'n/a'", ex.Message);
    }

    [Fact]
    public void A_failing_ffmpeg_reports_the_last_line_it_printed()
    {
        _runner.ExitCode = 1;
        _runner.ErrorLines = new[] { "[mp3 @ 0x1] Header missing", "", "Error while decoding stream #0:0: Invalid data" };
        var ex = Assert.Throws<AudioDecodeException>(() => Decoder().Decode(Input("bad.mp3"), TestContext.Current.CancellationToken));
        Assert.Equal("could not decode bad.mp3: Error while decoding stream #0:0: Invalid data", ex.Message);
    }

    [Fact]
    public void When_the_error_line_slipped_past_the_reader_ffmpeg_is_asked_again_for_the_reason()
    {
        _runner.ExitCode = 1;
        _runner.Diagnostic = new(1, "", "bad.mp3: Invalid data found when processing input\n");
        var ex = Assert.Throws<AudioDecodeException>(() => Decoder().Decode(Input("bad.mp3"), TestContext.Current.CancellationToken));
        Assert.Equal("could not decode bad.mp3: bad.mp3: Invalid data found when processing input", ex.Message);
        var diagnostic = _runner.Runs.Last();
        Assert.Contains("null", diagnostic.Arguments);
    }

    [Fact]
    public void Zero_frames_is_an_error_even_when_ffmpeg_exits_cleanly()
    {
        _runner.Output = new byte[7]; // less than one frame
        var ex = Assert.Throws<AudioDecodeException>(() => Decoder().Decode(Input("empty.wav"), TestContext.Current.CancellationToken));
        Assert.Equal("could not decode empty.wav: no audio in file", ex.Message);
    }
}
