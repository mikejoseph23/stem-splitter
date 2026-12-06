using StemSplitter.Core.Commands;
using StemSplitter.Core.Platform;
using StemSplitter.Platform.Audio;

namespace StemSplitter.Core.Tests;

/// <summary>Export formats (names, file names, estimates) and the OS AAC encoder behind M4A export.</summary>
public class ExportFormatAndEncoderTests
{
    [Theory]
    [InlineData(null, false, ExportFormat.Wav)]
    [InlineData("wav", false, ExportFormat.Wav)]
    [InlineData("M4A", false, ExportFormat.M4a)]
    [InlineData("aac", false, ExportFormat.M4a)]
    [InlineData("mp3", false, ExportFormat.Mp3)]
    [InlineData(null, true, ExportFormat.Mp3)]
    [InlineData("mp3", true, ExportFormat.Mp3)]
    public void Formats_parse_from_the_format_option_and_the_old_mp3_switch(string? name, bool mp3, ExportFormat expected) =>
        Assert.Equal(expected, ExportFormats.Parse(name, mp3));

    [Fact]
    public void An_unknown_format_or_a_format_that_contradicts_mp3_is_refused_with_the_choices()
    {
        var unknown = Assert.Throws<CommandException>(() => ExportFormats.Parse("ogg"));
        Assert.Contains("wav", unknown.Message);
        Assert.Contains("m4a", unknown.Message);
        Assert.Throws<CommandException>(() => ExportFormats.Parse("wav", mp3: true));
    }

    [Fact]
    public void Each_stem_is_a_file_named_after_it_in_a_folder_named_after_the_song()
    {
        var root = Path.Combine(Path.GetTempPath(), "exports");
        Assert.Equal(Path.Combine(root, "AC_DC_ Back in Black"), StemExporter.FolderPath(root, "AC/DC: Back in Black"));
        Assert.Equal(Path.Combine(root, "Song", "vocals.m4a"), StemExporter.StemPath(root, "Song", "vocals", ExportFormat.M4a));
        Assert.Equal(Path.Combine(root, "Song", "drums.wav"), StemExporter.StemPath(root, "Song", "drums", ExportFormat.Wav));
        Assert.Equal(Path.Combine(root, "Song", "bass.mp3"), StemExporter.StemPath(root, "Song", "bass", ExportFormat.Mp3));
    }

    [Fact]
    public void The_estimate_is_exact_for_WAV_and_follows_the_bitrate_for_compressed_files()
    {
        // 3 minutes of 44.1 kHz stereo, four stems.
        Assert.Equal(4 * (44 + 180L * 44100 * 2 * 2), ExportFormats.EstimateBytes(ExportFormat.Wav, 180, 2, 44100, 4, 256_000));
        var m4a = ExportFormats.EstimateBytes(ExportFormat.M4a, 180, 2, 44100, 4, 256_000);
        Assert.InRange(m4a, 4 * 180L * 32_000, 4 * 180L * 32_000 * 11 / 10); // 256 kbps is 32 kB a second, plus a little
        Assert.True(ExportFormats.EstimateBytes(ExportFormat.Mp3, 180, 2, 44100, 4, 0) > m4a); // MP3 is written at 320 kbps
        Assert.Equal(0, ExportFormats.EstimateBytes(ExportFormat.Wav, 180, 2, 44100, 0, 0));
    }

    [Fact]
    public void This_computers_encoder_writes_an_M4A_that_decodes_back_to_the_same_length_and_loudness()
    {
        var os = BuiltInFixtures.CurrentOs();
        var encoder = new ShimPlatformEncoder(os);
        if (os == PlatformKind.Linux)
        {
            Assert.False(encoder.M4a.Supported);
            return;
        }
        Assert.True(encoder.M4a.Supported, encoder.M4a.Reason);

        const int rate = 44100, frames = rate * 2;
        var samples = new float[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            samples[2 * i] = (float)(0.5 * Math.Sin(2 * Math.PI * 440 * i / rate));
            samples[2 * i + 1] = (float)(0.25 * Math.Sin(2 * Math.PI * 660 * i / rate));
        }
        var blocks = Enumerable.Range(0, (frames + 9999) / 10000)
            .Select(b => new ReadOnlyMemory<float>(samples, b * 20000, Math.Min(20000, samples.Length - b * 20000)));
        var dir = Path.Combine(BuiltInFixtures.Scratch(), "m4a-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "tone.m4a");
        try
        {
            encoder.EncodeM4a(blocks, 2, rate, path, TestContext.Current.CancellationToken);
            Assert.True(File.Exists(path));
            Assert.Equal(["tone.m4a"], Directory.GetFiles(dir).Select(Path.GetFileName)); // no partial file left behind
            Assert.InRange(new FileInfo(path).Length, 10_000, 200_000); // about 2 s at 192 to 256 kbps

            using var reader = BuiltInFixtures.Shim.Open(path);
            Assert.Equal(2, reader.Channels);
            var decoded = new List<float>();
            var buffer = new float[8192];
            int n;
            while ((n = reader.Read(buffer)) > 0) decoded.AddRange(buffer.AsSpan(0, n * reader.Channels).ToArray());
            var decodedFrames = decoded.Count / 2;
            long expected = (long)frames * reader.SampleRate / rate;
            Assert.InRange(decodedFrames, expected - 4096, expected + 4096); // AAC pads by a frame or two

            double Rms(int channel)
            {
                double sum = 0;
                int count = 0;
                for (int i = decodedFrames / 4; i < decodedFrames * 3 / 4; i++) { sum += decoded[2 * i + channel] * decoded[2 * i + channel]; count++; }
                return Math.Sqrt(sum / count);
            }
            Assert.InRange(Rms(0), 0.5 / Math.Sqrt(2) * 0.9, 0.5 / Math.Sqrt(2) * 1.1);
            Assert.InRange(Rms(1), 0.25 / Math.Sqrt(2) * 0.9, 0.25 / Math.Sqrt(2) * 1.1);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void An_encode_that_fails_leaves_nothing_behind()
    {
        var os = BuiltInFixtures.CurrentOs();
        var encoder = new ShimPlatformEncoder(os);
        if (!encoder.M4a.Supported) return;
        var dir = Path.Combine(BuiltInFixtures.Scratch(), "m4a-fail-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        try
        {
            IEnumerable<ReadOnlyMemory<float>> Broken()
            {
                yield return new float[2048];
                throw new IOException("the stems file went away");
            }
            Assert.Throws<IOException>(() => encoder.EncodeM4a(Broken(), 2, 44100, Path.Combine(dir, "x.m4a"), TestContext.Current.CancellationToken));
            Assert.Empty(Directory.GetFiles(dir));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Demo_icons_are_neutral_tiles_the_same_every_time_and_only_for_apps()
    {
        var icons = new DemoAppIcons();
        Assert.True(icons.Availability.Supported);
        var chrome = icons.For(new CaptureTarget(CaptureKind.App, "com.google.Chrome", "Google Chrome"), 48)!;
        Assert.Equal(48, chrome.Width);
        Assert.Equal(48 * 48 * 4, chrome.Bgra.Length);
        Assert.Equal(chrome.Bgra, icons.For(new CaptureTarget(CaptureKind.App, "com.google.Chrome", "Google Chrome"), 48)!.Bgra);
        Assert.Equal(0, chrome.Bgra[3]); // the corner is transparent: a rounded tile
        Assert.Equal(255, chrome.Bgra[(24 * 48 + 8) * 4 + 3]); // the middle of an edge is drawn
        Assert.NotEqual(chrome.Bgra, icons.For(new CaptureTarget(CaptureKind.App, "com.apple.Music", "Music"), 48)!.Bgra); // each app its own color
        Assert.Null(icons.For(new CaptureTarget(CaptureKind.System, "system", "System"), 48));
        Assert.Null(new UnsupportedAppIcons("No icons here.").For(new CaptureTarget(CaptureKind.App, "x", "X"), 48));
    }
}
