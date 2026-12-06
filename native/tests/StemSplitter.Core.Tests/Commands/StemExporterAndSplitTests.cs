#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Buffers.Binary;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Handlers;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Jobs;

namespace StemSplitter.Core.Tests;

public class StemExporterAndSplitTests : IDisposable
{
    private readonly JobRig _rig = new();

    public void Dispose() => _rig.Dispose();

    private StemExporter Exporter() => new(_rig.Library, encoder: null!, new StemSplitter.Core.Platform.UnsupportedPlatformEncoder("No M4A in tests.")); // WAV never touches the encoder

    private SplitHandler Split()
    {
        _rig.Manager.Start();
        return new SplitHandler(new Lazy<JobManager>(_rig.Manager), _rig.Library, Exporter());
    }

    private static async Task<object> Run(ICommandHandler handler, object args, IProgress<CommandProgress>? progress = null, CancellationToken ct = default) =>
        await handler.HandleAsync(System.Text.Json.JsonSerializer.SerializeToElement(args, CommandJson.Options), new CommandContext(progress, ct));

    [Theory]
    [InlineData("Song", "Song")]
    [InlineData("AC/DC: Back in Black", "AC_DC_ Back in Black")]
    [InlineData("what?*\"<>|", "what______")]
    [InlineData("  trailing dots...", "trailing dots")]
    [InlineData("...", "track")]
    [InlineData("", "track")]
    public void File_names_are_safe_on_every_OS(string name, string expected) =>
        Assert.Equal(expected, StemExporter.SafeName(name));

    [Fact]
    public async Task Split_writes_one_WAV_per_stem_in_a_folder_named_after_the_input_with_the_samples_the_model_made()
    {
        string source = _rig.Source(3, 2500);
        string output = _rig.Temp.Combine("out");
        var reported = new List<CommandProgress>();

        var result = (SplitResult)await Run(Split(), new { input = source, outputDir = output }, new InlineProgress(reported.Add));

        string folder = Path.Combine(output, Path.GetFileNameWithoutExtension(source));
        Assert.Equal(folder, result.OutputDir);
        Assert.Equal(new[] { "drums.wav", "bass.wav" }, result.Files.Select(Path.GetFileName));
        Assert.All(result.Files, f => Assert.True(File.Exists(f)));
        Assert.Equal(_rig.IdOf(source), result.TrackId);

        // The bytes are the stems the separator produced, as 16-bit PCM after the library's rounding.
        var bytes = File.ReadAllBytes(result.Files[1]);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal(44 + 2500 * 2 * 2, bytes.Length);
        short left = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(44 + 100 * 4));
        Assert.Equal((short)Math.Round(FakeSeparator.Expected(3, 1, 0, 100) * 32767), left);
        Assert.Contains(reported, p => p.Fraction is >= 1);
    }

    [Fact]
    public async Task Split_of_the_same_file_again_reuses_the_library_and_decodes_nothing()
    {
        string source = _rig.Source(3, 2500);
        await Run(Split(), new { input = source, outputDir = _rig.Temp.Combine("out1") });
        int decodes = _rig.Decoder.Decoded.Count;
        await Run(Split(), new { input = source, outputDir = _rig.Temp.Combine("out2") });
        Assert.Equal(decodes, _rig.Decoder.Decoded.Count);
        Assert.True(File.Exists(_rig.Temp.Combine("out2", Path.GetFileNameWithoutExtension(source), "drums.wav")));
    }

    [Fact]
    public async Task Split_says_why_it_cannot_run()
    {
        var split = Split();
        var missing = await Assert.ThrowsAsync<CommandException>(() => Run(split, new { input = _rig.Temp.Combine("nope.mp3") }));
        Assert.Contains("There is no file at", missing.Message);

        var model = await Assert.ThrowsAsync<CommandException>(() => Run(split, new { input = _rig.Source(1, 100), model = "htdemucs_ft" }));
        Assert.Contains("htdemucs_ft", model.Message);
        Assert.Contains("models list", model.Message);

        string bad = LibraryTestFile("bad.bin", "bad");
        var decode = await Assert.ThrowsAsync<AudioDecodeException>(() => Run(split, new { input = bad }));
        Assert.Contains("not audio", decode.Message);

        var none = await Assert.ThrowsAsync<CommandException>(() => Run(split, new { }));
        Assert.Equal("An input file is needed.", none.Message);
    }

    [Fact]
    public async Task A_split_that_the_caller_gives_up_on_stops_waiting_and_keeps_the_track()
    {
        string source = _rig.Source(5, 5000);
        var gate = _rig.Separator.Arm(); // the worker stops inside the first chunk until the gate opens
        using var cts = new CancellationTokenSource();
        var running = Run(Split(), new { input = source, outputDir = _rig.Temp.Combine("out") }, null, cts.Token);

        gate.WaitEntered();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        Assert.True(_rig.Library.Has(_rig.IdOf(source))); // what was done stays, and can be finished later
        gate.Open();
    }

    [Fact]
    public async Task Export_writes_chosen_stems_in_track_order_and_names_a_stem_that_does_not_exist()
    {
        string source = _rig.Source(7, 2500);
        await Run(Split(), new { input = source, outputDir = _rig.Temp.Combine("first") });
        string id = _rig.IdOf(source);
        var export = new ExportHandler(_rig.Library, Exporter());

        var result = (SplitResult)await Run(export, new { id, outputDir = _rig.Temp.Combine("second"), stem = new[] { "BASS" } });
        Assert.Equal("bass.wav", Path.GetFileName(Assert.Single(result.Files)));
        Assert.Equal(Path.Combine(_rig.Temp.Combine("second"), "track-7-2500"), result.OutputDir); // the track's title

        var bad = await Assert.ThrowsAsync<CommandException>(() => Run(export, new { id, stem = new[] { "kazoo" } }));
        Assert.Contains("drums, bass", bad.Message);
        var unknown = await Assert.ThrowsAsync<CommandException>(() => Run(export, new { id = "nope" }));
        Assert.Contains("library list", unknown.Message);
    }

    [Fact]
    public async Task Export_of_a_track_that_is_not_finished_says_how_far_it_got()
    {
        string source = _rig.Source(9, 5000);
        var info = _rig.Library.CreateTrack(LibraryKit.Track(_rig.IdOf(source), source, 5000, 1000));
        var export = new ExportHandler(_rig.Library, Exporter());
        var ex = await Assert.ThrowsAsync<CommandException>(() => Run(export, new { id = info.Id }));
        Assert.Contains("0 of 5 parts", ex.Message);
    }

    [Fact]
    public async Task Export_to_M4A_where_the_OS_has_no_encoder_says_why_and_writes_nothing()
    {
        string source = _rig.Source(11, 2500);
        await Run(Split(), new { input = source, outputDir = _rig.Temp.Combine("first") });
        var export = new ExportHandler(_rig.Library, Exporter());
        var ex = await Assert.ThrowsAsync<CommandException>(() => Run(export, new { id = _rig.IdOf(source), outputDir = _rig.Temp.Combine("m4a"), format = "m4a" }));
        Assert.Equal("No M4A in tests.", ex.Message);
        Assert.False(Directory.Exists(_rig.Temp.Combine("m4a")));
    }

    [Fact]
    public async Task Reveal_by_track_shows_the_songs_file_and_names_a_track_that_does_not_exist()
    {
        string source = _rig.Source(12, 2500);
        await Run(Split(), new { input = source, outputDir = _rig.Temp.Combine("first") });
        var shell = new RecordingShell();
        var reveal = new ShellRevealHandler(shell, _rig.Library);

        await Run(reveal, new { track = _rig.IdOf(source) });
        var shown = Assert.Single(shell.Revealed);
        Assert.True(File.Exists(shown) || Directory.Exists(shown));

        var unknown = await Assert.ThrowsAsync<CommandException>(() => Run(reveal, new { track = "nope" }));
        Assert.Contains("library list", unknown.Message);
        var nothing = await Assert.ThrowsAsync<CommandException>(() => Run(reveal, new { }));
        Assert.Single(shell.Revealed);
        Assert.NotEmpty(nothing.Message);
    }

    private sealed class RecordingShell : StemSplitter.Core.Platform.IShellIntegration
    {
        public List<string> Revealed { get; } = [];
        public StemSplitter.Core.Platform.Capability Availability => StemSplitter.Core.Platform.Capability.Yes;
        public Task RevealFileAsync(string path, CancellationToken ct = default) { Revealed.Add(path); return Task.CompletedTask; }
        public Task OpenUrlAsync(Uri url, CancellationToken ct = default) => Task.CompletedTask;
    }

    private string LibraryTestFile(string name, string content) => LibraryKit.WriteSource(_rig.Temp.Path, name, content);

    private sealed class InlineProgress : IProgress<CommandProgress>
    {
        private readonly Action<CommandProgress> _handler;

        public InlineProgress(Action<CommandProgress> handler) => _handler = handler;

        public void Report(CommandProgress value) => _handler(value);
    }
}
