#pragma warning disable xUnit1051
using StemSplitter.Core.Audio;
using StemSplitter.Core.Recording;
using StemSplitter.Platform;
using StemSplitter.Tests;

namespace StemSplitter.Core.Tests.Recording;

/// <summary>The MP3 copy against the real <c>ffmpeg</c>: a recording's WAV in, an MP3 of the same length beside it, the WAV untouched.</summary>
[Slow]
public class RecordingSlowTests
{
    [Fact]
    public async Task A_recorded_wav_converts_to_an_mp3_of_the_same_length_and_the_wav_stays_byte_for_byte()
    {
        using var rig = new RecorderRig();
        rig.QueueStems(0, 2 * RecorderRig.Rate);
        string wav = rig.Recorder.Start(new RecordRequest("Slow", false, default));
        rig.Play(2 * RecorderRig.Rate);
        rig.Recorder.Stop();
        var before = File.ReadAllBytes(wav);

        var converter = new Mp3Converter(FfmpegFixtures.Locator, new SystemProcessRunner());
        var outcome = await converter.ConvertAsync(wav);

        Assert.Null(outcome.Error);
        Assert.Equal(Path.ChangeExtension(wav, ".mp3"), outcome.Path);
        Assert.True(new FileInfo(outcome.Path!).Length > 1000);
        Assert.Equal(before, File.ReadAllBytes(wav));
        Assert.Empty(Directory.GetFiles(rig.Folder, "*.tmp"));

        // The MP3 decodes back to about the two seconds that were recorded (the encoder adds a little padding).
        var decoded = new FfmpegDecoder(FfmpegFixtures.Locator, new SystemProcessRunner()).Decode(outcome.Path!, TestContext.Current.CancellationToken);
        Assert.InRange(decoded.Length, 2 * RecorderRig.Rate - 3000, 2 * RecorderRig.Rate + 3000);
    }

    [Fact]
    public async Task A_file_ffmpeg_cannot_read_fails_with_a_sentence_and_leaves_no_partial_mp3()
    {
        using var rig = new RecorderRig();
        string bogus = Path.Combine(rig.Folder, "not audio.wav");
        File.WriteAllText(bogus, "this is not a wav file");

        var outcome = await new Mp3Converter(FfmpegFixtures.Locator, new SystemProcessRunner()).ConvertAsync(bogus);

        Assert.Null(outcome.Path);
        Assert.Contains("The MP3 copy was not made", outcome.Error);
        Assert.Empty(Directory.GetFiles(rig.Folder, "*.mp3*"));
        Assert.True(File.Exists(bogus));
    }
}
