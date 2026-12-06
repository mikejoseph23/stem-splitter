#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text.Json.Nodes;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Handlers;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Core.Settings;
using StemSplitter.Core.Tests.Models;

namespace StemSplitter.Core.Tests;

/// <summary>The <c>decoder</c> setting on disk, and what <c>doctor</c> and <c>load</c> say about it.</summary>
public class DecoderSettingAndDoctorTests : IDisposable
{
    private readonly ModelTestPaths _paths = new();

    public void Dispose() => _paths.Dispose();

    [Fact]
    public void The_decoder_setting_defaults_to_automatic_is_saved_as_decoder_and_a_bad_value_reads_as_automatic()
    {
        using (var store = new SettingsStore(_paths, new SettingsStoreOptions { FlushDelay = TimeSpan.Zero }))
        {
            Assert.Equal(DecoderMode.Auto, store.Decoder);
            store.Decoder = DecoderMode.BuiltIn;
            Assert.Equal("builtin", ((JsonObject)JsonNode.Parse(File.ReadAllText(_paths.SettingsFile))!)["decoder"]!.GetValue<string>());
            store.Decoder = DecoderMode.Ffmpeg;
        }
        using (var store = new SettingsStore(_paths, new SettingsStoreOptions { FlushDelay = TimeSpan.Zero }))
        {
            Assert.Equal(DecoderMode.Ffmpeg, store.Decoder);
            store.Decoder = DecoderMode.Auto; // the default leaves no key behind
            Assert.Null(((JsonObject)JsonNode.Parse(File.ReadAllText(_paths.SettingsFile))!)["decoder"]);
            store.SetNode(SettingsStore.DecoderKey, JsonValue.Create("mp3-only"));
            Assert.Equal(DecoderMode.Auto, store.Decoder);
        }
    }

    [Theory]
    [InlineData("auto", DecoderMode.Auto)]
    [InlineData("BuiltIn", DecoderMode.BuiltIn)]
    [InlineData(" ffmpeg ", DecoderMode.Ffmpeg)]
    public void Names_read_case_insensitively(string text, DecoderMode expected)
    {
        Assert.True(DecoderNames.TryParse(text, out var mode));
        Assert.Equal(expected, mode);
        Assert.False(DecoderNames.TryParse("avfoundation", out _));
        Assert.Null(DecoderNames.KindOf("auto")); // a track's decoder is a kind, never "auto"
    }

    private static readonly ToolLocation Found = new("ffmpeg", "/usr/local/bin/ffmpeg", Capability.Yes);
    private static readonly ToolLocation Missing = new("ffmpeg", null, Capability.No("ffmpeg was not found."));
    private static readonly Capability BuiltIn = Capability.Yes;
    private static readonly Capability NoBuiltIn = Capability.No("This computer has no built-in decoder.");

    [Fact]
    public void A_missing_ffmpeg_is_optional_not_an_error_while_the_built_in_decoder_reads_songs()
    {
        var check = DoctorHandler.FFmpegCheckFor(DecoderMode.Auto, BuiltIn, "MP3 and WAV", Missing);
        Assert.False(check.Ok);
        Assert.True(check.Optional);
        Assert.Contains("MP3 and WAV", check.Fix);
        Assert.Contains("That is fine", check.Summary);
        Assert.Equal(DoctorHandler.FFmpegCheckFor(DecoderMode.BuiltIn, BuiltIn, "x", Missing).Optional, check.Optional);

        var found = DoctorHandler.FFmpegCheckFor(DecoderMode.Auto, BuiltIn, "MP3 and WAV", Found);
        Assert.True(found.Ok);
        Assert.True(found.Optional); // the app would work without it
    }

    [Fact]
    public void A_missing_ffmpeg_is_an_error_when_the_setting_is_ffmpeg_or_there_is_no_built_in_decoder()
    {
        foreach (var check in new[]
        {
            DoctorHandler.FFmpegCheckFor(DecoderMode.Ffmpeg, BuiltIn, "MP3 and WAV", Missing),
            DoctorHandler.FFmpegCheckFor(DecoderMode.Auto, NoBuiltIn, "", Missing),
        })
        {
            Assert.False(check.Ok);
            Assert.False(check.Optional);
            Assert.NotNull(check.Fix);
        }
        Assert.False(DoctorHandler.FFmpegCheckFor(DecoderMode.Ffmpeg, BuiltIn, "x", Found).Optional);
    }

    [Fact]
    public void The_decoder_line_says_which_decoder_opens_songs()
    {
        Assert.Contains("ffmpeg only", DoctorHandler.DecoderCheckFor(DecoderMode.Ffmpeg, BuiltIn, "MP3", true).Summary);
        Assert.Contains("MP3 and WAV; ffmpeg opens anything else", DoctorHandler.DecoderCheckFor(DecoderMode.Auto, BuiltIn, "MP3 and WAV", true).Summary);
        Assert.Contains("which is not installed", DoctorHandler.DecoderCheckFor(DecoderMode.Auto, BuiltIn, "MP3 and WAV", false).Summary);
        Assert.Contains("built-in decoder, which reads MP3 and WAV", DoctorHandler.DecoderCheckFor(DecoderMode.BuiltIn, BuiltIn, "MP3 and WAV", false).Summary);

        var noneAuto = DoctorHandler.DecoderCheckFor(DecoderMode.Auto, NoBuiltIn, "", ffmpegInstalled: true);
        Assert.True(noneAuto.Ok); // ffmpeg opens songs instead
        Assert.False(DoctorHandler.DecoderCheckFor(DecoderMode.Auto, NoBuiltIn, "", ffmpegInstalled: false).Ok);
        var noneBuiltIn = DoctorHandler.DecoderCheckFor(DecoderMode.BuiltIn, NoBuiltIn, "", true);
        Assert.False(noneBuiltIn.Ok);
        Assert.Contains("Automatic or ffmpeg", noneBuiltIn.Fix);
    }

    private sealed class RefusingPlayer(Exception failure) : IPlayer
    {
        public PlayerSnapshot Current => PlayerSnapshot.Empty;
        public event Action<PlayerSnapshot>? Changed { add { } remove { } }
        public void ReadLevels(Span<float> stemPeaks, out float monitorPeak, out float masterPeak) { monitorPeak = 0; masterPeak = 0; }
        public Task<PlayerTrack?> LoadFileAsync(string path, string? title = null, CancellationToken ct = default) => throw failure;
        public Task<PlayerTrack?> LoadTrackAsync(string trackId, CancellationToken ct = default) => throw failure;
        public void Play() { }
        public void Pause() { }
        public void Seek(double seconds) { }
        public void SetLoop(double? startSeconds, double? endSeconds, LoopSnap? snap = null) { }
        public void SetLoopBars(int count, double? fromSeconds = null) { }
        public void ShiftLoop(bool forward) { }
        public void ScaleLoop(bool doubled) { }
        public void SetTrainer(TrainerChange change) { }
        public void StopTrainer() { }
        public void SetLoopOn(bool on) { }
        public void ClearLoop() { }
        public void SetCountIn(bool? on, int? beats, double? bpm, bool? fromLoopStart) { }
        public void ClearTempo() { }
        public void SetTempo(TempoChange change) { }
        public PlayerTempoGrid ReadTempoGrid() => throw new PlayerRefusedException("no track");
        public void SetStemGain(string stem, double db) { }
        public void SetStemMute(string stem, bool on) { }
        public void SetStemSolo(string stem, bool on) { }
        public void SetMasterGain(double db) { }
        public void SetSoloOthers(double db) { }
        public void ResetMixer() { }
        public void SetSpeed(double speed) { }
        public void SetTranspose(int semitones) { }
        public void ClearMutesAndSolos() { }
        public void SetOutputDevice(string? deviceId) { }
    }

    [Fact]
    public async Task Load_gives_the_needs_ffmpeg_code_when_the_song_needs_ffmpeg_and_there_is_none_so_the_app_can_show_its_guide()
    {
        var file = Path.Combine(_paths.Scratch, "song.ogg");
        File.WriteAllText(file, "x");
        var handler = new LoadHandler(new Lazy<IPlayer>(new RefusingPlayer(new FfmpegNotFoundException("Opening OGG files needs ffmpeg, and ffmpeg is not installed."))));

        var ex = await Assert.ThrowsAsync<CommandException>(() => handler.HandleAsync(
            System.Text.Json.JsonSerializer.SerializeToElement(new { path = file }), new CommandContext(null, CancellationToken.None)));
        Assert.Equal("decoder.needsFfmpeg", ex.Code);
        Assert.Contains("OGG", ex.Message);

        // An ordinary decode failure is not the guide.
        var plain = new LoadHandler(new Lazy<IPlayer>(new RefusingPlayer(new AudioDecodeException("could not decode song.ogg: damaged"))));
        var other = await Assert.ThrowsAsync<CommandException>(() => plain.HandleAsync(
            System.Text.Json.JsonSerializer.SerializeToElement(new { path = file }), new CommandContext(null, CancellationToken.None)));
        Assert.Null(other.Code);
    }
}
