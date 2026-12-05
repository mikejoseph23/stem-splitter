using StemSplitter.Core.Audio;
using StemSplitter.Core.Jobs;
using StemSplitter.Core.Library;

namespace StemSplitter.Core.Tests;

/// <summary>
/// A track's chunks line up only if every decode of its source starts at the same sample. Two decoders can differ by a few
/// hundred samples at the start (encoder delay), so a track that has separated chunks must resume with the decoder that
/// made them, whatever the setting says, and fail rather than decode with the other one.
/// </summary>
public class DecoderResumeTests
{
    /// <summary>Decodes like <see cref="FakeDecoder"/> and says which decoder it was, recording what was required.</summary>
    private sealed class KindedDecoder : IAudioDecoder
    {
        private readonly FakeDecoder _content = new();

        public DecoderKind Preferred { get; set; } = DecoderKind.BuiltIn;
        public bool FfmpegInstalled { get; set; } = true;
        public List<DecoderKind?> Required { get; } = [];

        public AudioBuffer Decode(string path, CancellationToken ct = default) => DecodeFor(path, null, ct).Audio;

        public DecodeResult DecodeFor(string path, DecoderKind? require, CancellationToken ct = default)
        {
            Required.Add(require);
            var kind = require ?? Preferred;
            if (kind == DecoderKind.Ffmpeg && !FfmpegInstalled) throw new FfmpegNotFoundException("ffmpeg was not found.");
            return new DecodeResult(_content.Decode(path, ct), kind);
        }
    }

    private sealed class Rig : IDisposable
    {
        public Rig(string? root = null, KindedDecoder? decoder = null)
        {
            Temp = new TempDir("stem-decoder");
            Root = root ?? Temp.Combine("lib");
            Library = new StemLibrary(Root);
            Decoder = decoder ?? new KindedDecoder();
            Separator = new FakeSeparator();
            Manager = new JobManager(Library, Separator, Decoder, new JobManagerOptions { ChunkSamples = 1000, FollowPoll = TimeSpan.FromMilliseconds(20) });
        }

        public TempDir Temp { get; }
        public string Root { get; }
        public StemLibrary Library { get; }
        public KindedDecoder Decoder { get; }
        public FakeSeparator Separator { get; }
        public JobManager Manager { get; }

        public string Source(int seed, long length) => LibraryKit.WriteSource(Temp.Path, $"track-{seed}-{length}.bin", FakeDecoder.Content(seed, length));

        public string DecoderFile(string id) => Path.Combine(Root, id, LibraryFormat.DecoderFile);

        public void Dispose()
        {
            Manager.Dispose();
            Library.Dispose();
            Temp.Dispose();
        }
    }

    /// <summary>Separates two of five chunks, then stops, the way a quit part way through does.</summary>
    private static string StartAndStopAfterTwoChunks(string root, string source, KindedDecoder decoder)
    {
        using var first = new Rig(root, decoder);
        first.Separator.FailOn = (_, index) => index >= 2;
        string id = first.Manager.Submit(source).Id;
        first.Manager.Start();
        Assert.True(SpinWait.SpinUntil(() => first.Library.Info(id).ChunksReady.Count(r => r) == 2 && first.Manager.Status(id).State == JobState.Error, TimeSpan.FromSeconds(20)));
        first.Manager.Stop();
        return id;
    }

    [Fact]
    public void A_track_started_with_the_built_in_decoder_is_marked_and_one_started_with_ffmpeg_is_not()
    {
        using var rig = new Rig();
        string a = rig.Manager.Submit(rig.Source(1, 3000)).Id;
        Assert.Equal("builtin", File.ReadAllText(rig.DecoderFile(a)).Trim());
        Assert.Equal(DecoderKind.BuiltIn, rig.Library.DecoderOf(a));

        rig.Decoder.Preferred = DecoderKind.Ffmpeg;
        string b = rig.Manager.Submit(rig.Source(2, 3000)).Id;
        Assert.False(File.Exists(rig.DecoderFile(b))); // what the web version would have made: nothing extra in the folder
        Assert.Equal(DecoderKind.Ffmpeg, rig.Library.DecoderOf(b));
    }

    [Fact]
    public void A_track_with_separated_chunks_resumes_with_the_decoder_that_made_them_even_when_the_setting_has_changed()
    {
        using var temp = new TempDir("stem-decoder-resume");
        var root = temp.Combine("lib");
        var source = LibraryKit.WriteSource(temp.Path, "song.bin", FakeDecoder.Content(1, 5000));
        var decoder = new KindedDecoder { Preferred = DecoderKind.BuiltIn };
        string id = StartAndStopAfterTwoChunks(root, source, decoder);

        // The person has since chosen "ffmpeg only": the decoder would now prefer ffmpeg for a new song.
        var later = new KindedDecoder { Preferred = DecoderKind.Ffmpeg };
        using var second = new Rig(root, later);
        second.Manager.Resume(id);
        Assert.Equal([DecoderKind.BuiltIn], later.Required.Select(r => r ?? DecoderKind.Ffmpeg));
        Assert.Equal(DecoderKind.BuiltIn, later.Required[0]); // it was required by name, not left to the setting
        second.Manager.Start();
        Assert.True(second.Manager.WaitIdle(TimeSpan.FromSeconds(30)));
        Assert.True(second.Library.IsComplete(id));
    }

    [Fact]
    public void A_track_with_no_decoder_file_is_an_ffmpeg_track_and_resumes_only_with_ffmpeg()
    {
        using var temp = new TempDir("stem-decoder-legacy");
        var root = temp.Combine("lib");
        var source = LibraryKit.WriteSource(temp.Path, "song.bin", FakeDecoder.Content(1, 5000));
        string id = StartAndStopAfterTwoChunks(root, source, new KindedDecoder { Preferred = DecoderKind.Ffmpeg });
        Assert.False(File.Exists(Path.Combine(root, id, LibraryFormat.DecoderFile)));

        var later = new KindedDecoder { Preferred = DecoderKind.BuiltIn };
        using var second = new Rig(root, later);
        second.Manager.Resume(id);
        Assert.Equal(DecoderKind.Ffmpeg, later.Required[0]);
    }

    [Fact]
    public void Resuming_an_ffmpeg_track_with_no_ffmpeg_fails_with_the_ffmpeg_message_and_never_decodes_with_the_other_decoder()
    {
        using var temp = new TempDir("stem-decoder-nofmpeg");
        var root = temp.Combine("lib");
        var source = LibraryKit.WriteSource(temp.Path, "song.bin", FakeDecoder.Content(1, 5000));
        string id = StartAndStopAfterTwoChunks(root, source, new KindedDecoder { Preferred = DecoderKind.Ffmpeg });

        var later = new KindedDecoder { Preferred = DecoderKind.BuiltIn, FfmpegInstalled = false };
        using var second = new Rig(root, later);
        Assert.Throws<FfmpegNotFoundException>(() => second.Manager.Resume(id));
        Assert.Equal([DecoderKind.Ffmpeg], later.Required.Select(r => r!.Value));
        Assert.Equal(2, second.Library.Info(id).ChunksReady.Count(r => r)); // nothing was written
        Assert.Equal(JobState.Error, second.Manager.Status(id).State);
    }

    [Fact]
    public void A_track_with_no_separated_chunk_yet_is_free_to_change_decoder_and_its_mark_follows()
    {
        using var temp = new TempDir("stem-decoder-free");
        var root = temp.Combine("lib");
        var source = LibraryKit.WriteSource(temp.Path, "song.bin", FakeDecoder.Content(1, 3000));
        string id;
        using (var first = new Rig(root, new KindedDecoder { Preferred = DecoderKind.Ffmpeg }))
        {
            id = first.Manager.Submit(source).Id; // submitted, nothing separated yet
            first.Manager.Stop();
            first.Library.ReleaseWriter(id);
        }

        var later = new KindedDecoder { Preferred = DecoderKind.BuiltIn };
        using var second = new Rig(root, later);
        second.Manager.Resume(id);
        Assert.Null(later.Required[0]); // the setting decides
        Assert.Equal(DecoderKind.BuiltIn, second.Library.DecoderOf(id));
        second.Manager.Start();
        Assert.True(second.Manager.WaitIdle(TimeSpan.FromSeconds(30)));
        Assert.True(second.Library.IsComplete(id));
    }

    [Fact]
    public void Submitting_the_same_file_again_does_not_change_the_decoder_of_a_track_that_has_chunks()
    {
        using var temp = new TempDir("stem-decoder-resubmit");
        var root = temp.Combine("lib");
        var source = LibraryKit.WriteSource(temp.Path, "song.bin", FakeDecoder.Content(1, 5000));
        string id = StartAndStopAfterTwoChunks(root, source, new KindedDecoder { Preferred = DecoderKind.BuiltIn });

        var later = new KindedDecoder { Preferred = DecoderKind.Ffmpeg };
        using var second = new Rig(root, later);
        second.Manager.Submit(source); // the person opens the same song again
        Assert.Equal(DecoderKind.BuiltIn, later.Required[0]);
        Assert.Equal(DecoderKind.BuiltIn, second.Library.DecoderOf(id));
    }
}
