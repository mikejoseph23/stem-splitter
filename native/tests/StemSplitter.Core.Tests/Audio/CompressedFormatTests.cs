using StemSplitter.Core.Audio;

namespace StemSplitter.Core.Tests;

/// <summary>
/// One second of the test signal as MP3 (LAME) and as AAC in M4A, checked in as small files so every lane reads a real
/// compressed file. The built-in decoder must start where the source starts (lag 0) and be as long as the source, give or
/// take the encoder's own padding, on each OS: that is what keeps a library track's chunks lined up.
/// </summary>
public class CompressedFormatTests
{
    private const int Frames = 44100;

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Audio", "Fixtures", name);

    private static void AssertLooksLikeTheSource(string file, int lengthTolerance)
    {
        var shim = BuiltInFixtures.Shim;
        string ext = Path.GetExtension(file);
        Assert.SkipUnless(shim.Availability.Supported && shim.Extensions.Contains(ext), $"this computer's built-in decoder does not read {ext} files");

        var source = BuiltInFixtures.Signal(1, 44100);
        var left = new float[Frames];
        for (int i = 0; i < Frames; i++) left[i] = source[2 * i];

        var audio = new BuiltInAudioDecoder(shim).Decode(Fixture(file), TestContext.Current.CancellationToken);
        int lag = BuiltInFixtures.BestLag(left, audio.Channel(0), 6000, window: 30000, start: 6000);
        Assert.True(lag == 0 && Math.Abs(audio.Length - Frames) <= lengthTolerance,
            $"{file}: {audio.Length} frames (the source has {Frames}) and the decoded audio is {lag} samples late");
        Assert.True(BuiltInFixtures.SnrDb(left, audio.Channel(0)) > 10, $"{file}: does not resemble the source");
    }

    [Fact]
    public void An_mp3_starts_at_the_source_and_is_as_long_as_it() => AssertLooksLikeTheSource("one-second.mp3", 2);

    [Fact]
    public void An_m4a_starts_at_the_source_and_is_as_long_as_it_within_the_encoders_padding() => AssertLooksLikeTheSource("one-second.m4a", 1100);
}
