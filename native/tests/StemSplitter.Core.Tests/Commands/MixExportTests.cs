using System.Buffers.Binary;
using System.Text;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Handlers;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Library;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Tests;

/// <summary><c>export --mix</c>: the chosen stems added up in one file, its level and its name.</summary>
public class MixExportTests : IDisposable
{
    private static readonly string[] Four = ["drums", "bass", "other", "vocals"];

    private readonly TempDir _temp = new("stem-mix");
    private readonly StemLibrary _library;
    private readonly RecordingEncoder _encoder = new();

    public MixExportTests() => _library = LibraryKit.Open(_temp.Combine("lib"));

    public void Dispose()
    {
        _library.Dispose();
        _temp.Dispose();
    }

    /// <summary>A finished song whose stem <c>s</c> holds <paramref name="value"/>(s, channel, sample).</summary>
    private string Song(Func<int, int, long, float> value, int samples = 2500, string title = "Song")
    {
        string source = LibraryKit.WriteSource(_temp.Path, "song.bin", "song");
        _library.CreateTrack(new NewTrack("t-1", title, "htdemucs", Four, samples, source, samples));
        var data = new float[4 * 2 * samples];
        for (int s = 0; s < 4; s++)
            for (int c = 0; c < 2; c++)
                for (int i = 0; i < samples; i++) data[(s * 2 + c) * samples + i] = value(s, c, i);
        _library.WriteChunk("t-1", 0, data);
        return "t-1";
    }

    private async Task<SplitResult> Export(object args, IProgress<CommandProgress>? progress = null, CancellationToken? ct = null) =>
        (SplitResult)await new ExportHandler(_library, new StemExporter(_library, encoder: null!, _encoder))
            .HandleAsync(System.Text.Json.JsonSerializer.SerializeToElement(args, CommandJson.Options), new CommandContext(progress, ct ?? TestContext.Current.CancellationToken));

    private static short[] Samples(string wav)
    {
        var bytes = File.ReadAllBytes(wav);
        return Enumerable.Range(0, (bytes.Length - 44) / 2).Select(i => BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(44 + i * 2))).ToArray();
    }

    [Fact]
    public async Task A_mix_is_the_sum_of_the_chosen_stems_at_their_own_level_in_one_file()
    {
        string id = Song((s, c, i) => LibraryKit.Value(3, s, c, i) / 2);
        string output = _temp.Combine("out");
        var result = await Export(new { id, outputDir = output, mix = true, except = new[] { "Vocals" } });

        string file = Assert.Single(result.Files);
        Assert.Equal(Path.Combine(output, "Song", "Song (no vocals).wav"), file);
        Assert.Equal(Path.Combine(output, "Song"), result.OutputDir);
        Assert.Equal([file], Directory.GetFiles(result.OutputDir));

        // The same as adding up the separate files, to a rounding step.
        var separate = await Export(new { id, outputDir = _temp.Combine("separate"), stem = new[] { "drums", "bass", "other" } });
        var stems = separate.Files.Select(Samples).ToList();
        var mixed = Samples(file);
        Assert.Equal(2500 * 2, mixed.Length);
        Assert.Contains(mixed, x => Math.Abs((int)x) > 3000);
        for (int i = 0; i < mixed.Length; i++) Assert.InRange(mixed[i] - stems.Sum(s => s[i]), -1, 1);
        Assert.Equal(File.ReadAllBytes(separate.Files[0])[..44], File.ReadAllBytes(file)[..44]); // the same WAV header
    }

    [Fact]
    public async Task A_sum_over_full_scale_is_lowered_as_a_whole_and_not_clipped()
    {
        // Three stems of a ramp up to 0.6 each: the sum would peak at 1.8.
        string id = Song((s, c, i) => s == 3 ? 0 : (c == 0 ? 0.6f : -0.3f) * i / 2499);
        var mixed = Samples((await Export(new { id, outputDir = _temp.Combine("out"), mix = true })).Files[0]);
        Assert.Equal(32767, mixed.Max(x => Math.Abs((int)x)));
        for (int i = 0; i < 2500; i++) // still a straight ramp, and the channels keep their balance
        {
            Assert.InRange(mixed[i * 2] - 32767.0 * i / 2499, -2, 2);
            Assert.InRange(mixed[i * 2 + 1] + 32767.0 / 2 * i / 2499, -2, 2);
        }
    }

    [Fact]
    public async Task M4A_gets_the_same_lowered_mix()
    {
        string id = Song((s, _, i) => i == 1000 ? 0.5f : 0.05f);
        var result = await Export(new { id, outputDir = _temp.Combine("out"), mix = true, format = "m4a" });
        Assert.EndsWith("Song (all stems).m4a", Assert.Single(result.Files));
        Assert.Equal(2500 * 2, _encoder.Samples.Count);
        Assert.Equal(1, _encoder.Samples.Max(), 4);
        Assert.Equal(0.1, _encoder.Samples[0], 4);
    }

    [Fact]
    public async Task Leaving_a_stem_out_works_for_separate_files_too()
    {
        string id = Song((_, _, _) => 0.1f);
        var result = await Export(new { id, outputDir = _temp.Combine("out"), except = new[] { "vocals", "bass" } });
        Assert.Equal(["drums.wav", "other.wav"], result.Files.Select(Path.GetFileName));
    }

    [Fact]
    public async Task An_unknown_stem_and_a_mix_of_nothing_are_one_sentence_and_write_nothing()
    {
        string id = Song((_, _, _) => 0.1f);
        string output = _temp.Combine("out");
        var unknown = await Assert.ThrowsAsync<CommandException>(() => Export(new { id, outputDir = output, mix = true, except = new[] { "kazoo" } }));
        Assert.Equal("This track has no stem called \"kazoo\". Its stems are drums, bass, other, vocals.", unknown.Message);
        var nothing = await Assert.ThrowsAsync<CommandException>(() => Export(new { id, outputDir = output, mix = true, stem = new[] { "bass" }, except = new[] { "bass" } }));
        Assert.Equal("Every stem is left out, so there is nothing to export.", nothing.Message);
        Assert.False(Directory.Exists(output));
    }

    [Theory]
    [InlineData(0.1)] // while the peak is measured
    [InlineData(0.6)] // while the file is written
    public async Task A_cancelled_mix_leaves_no_file_and_keeps_the_one_that_was_there(double at)
    {
        string id = Song((_, _, _) => 0.1f, samples: 400_000);
        string folder = Directory.CreateDirectory(_temp.Combine("out", "Song")).FullName;
        string earlier = Path.Combine(folder, "Song (all stems).wav");
        File.WriteAllText(earlier, "earlier");
        using var cts = new CancellationTokenSource();
        var progress = new Inline(p => { if (p.Fraction >= at) cts.Cancel(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Export(new { id, outputDir = _temp.Combine("out"), mix = true }, progress, cts.Token));
        Assert.Equal([earlier], Directory.GetFiles(folder));
        Assert.Equal("earlier", File.ReadAllText(earlier));
    }

    [Fact]
    public async Task Progress_names_the_file_and_rises_to_the_end()
    {
        string id = Song((_, _, _) => 0.1f, samples: 400_000);
        var reports = new List<CommandProgress>();
        await Export(new { id, outputDir = _temp.Combine("out"), mix = true }, new Inline(reports.Add));
        Assert.Equal("Writing Song (all stems).wav", reports[0].Message);
        Assert.Contains(reports, r => r.Fraction is > 0.4 and < 0.6);
        Assert.Equal(reports.Select(r => r.Fraction).Order(), reports.Select(r => r.Fraction));
        Assert.Equal(1, reports[^1].Fraction);
    }

    [Theory]
    [InlineData("drums,bass,other,vocals", "all stems")]
    [InlineData("drums,bass,other", "no vocals")]
    [InlineData("other,drums", "no bass or vocals")] // in the song's order
    [InlineData("vocals", "vocals only")]
    [InlineData("", "")]
    public void A_mix_is_named_after_what_was_left_out_or_what_is_left_when_that_is_shorter(string chosen, string label) =>
        Assert.Equal(label, MixFileName.Label(Four, chosen.Split(',')));

    [Fact]
    public void Longer_lists_read_as_a_sentence()
    {
        string[] six = [.. Four, "guitar", "piano"];
        Assert.Equal("no vocals, guitar or piano", MixFileName.Label(six, ["drums", "bass", "other"]));
        Assert.Equal("guitar and piano only", MixFileName.Label(six, ["piano", "guitar"]));
    }

    [Theory]
    [InlineData("Song", "Song (no vocals).wav")]
    [InlineData("AC/DC: Back in Black?", "AC_DC_ Back in Black_ (no vocals).wav")]
    [InlineData("Wait...", "Wait... (no vocals).wav")]
    [InlineData("  ", "track (no vocals).wav")]
    public void The_file_name_is_safe_on_every_OS(string title, string expected) =>
        Assert.Equal(expected, MixFileName.For(title, Four, ["drums", "bass", "other"], ExportFormat.Wav));

    [Theory]
    [InlineData("a")]
    [InlineData("é")]
    [InlineData("🎸")]
    public void A_title_too_long_for_a_file_name_is_cut_and_what_was_left_out_stays(string letter)
    {
        string name = MixFileName.For(string.Concat(Enumerable.Repeat(letter, 250)), Four, ["drums", "bass", "other"], ExportFormat.M4a);
        Assert.InRange(Encoding.UTF8.GetByteCount(name), MixFileName.MaxBytes - 3, MixFileName.MaxBytes);
        Assert.EndsWith(letter + " (no vocals).m4a", name);
        Assert.Equal(name, Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(name))); // no character cut in half
    }

    private sealed class RecordingEncoder : IPlatformEncoder
    {
        public List<float> Samples { get; } = [];
        public Capability M4a => Capability.Yes;
        public int M4aBitsPerSecond => 256_000;

        public void EncodeM4a(IEnumerable<ReadOnlyMemory<float>> interleavedBlocks, int channels, int sampleRate, string destPath, CancellationToken ct = default)
        {
            foreach (var block in interleavedBlocks) Samples.AddRange(block.ToArray());
        }
    }

    private sealed class Inline(Action<CommandProgress> handler) : IProgress<CommandProgress>
    {
        public void Report(CommandProgress value) => handler(value);
    }
}
