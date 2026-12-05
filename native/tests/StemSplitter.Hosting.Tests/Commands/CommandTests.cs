#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Player;

namespace StemSplitter.Hosting.Tests;

public class CommandTests : IAsyncLifetime
{
    private CommandRig _rig = null!;

    public async ValueTask InitializeAsync() => _rig = await CommandRig.StartAsync();

    public async ValueTask DisposeAsync() => await _rig.DisposeAsync();

    [Fact]
    public void Every_catalog_command_has_a_handler_in_the_host()
    {
        Assert.Equal(CommandCatalog.All.Select(s => s.Name), _rig.Bus.Catalog.Select(s => s.Name));
        foreach (var handler in _rig.App.Host.Services.GetServices<ICommandHandler>())
            Assert.Same(CommandCatalog.Get(handler.Spec.Name), handler.Spec);
    }

    // ------------------------------------------------------------------------------------------ library

    [Fact]
    public async Task Library_list_info_and_delete()
    {
        Assert.Empty((await _rig.Ok<LibraryListResult>("library.list")).Tracks);

        var track = _rig.MakeTrack("first");
        _rig.MakeTrack("second");
        var list = await _rig.Ok<LibraryListResult>("library.list");
        Assert.Equal(2, list.Tracks.Count);
        var listed = list.Tracks.Single(t => t.Id == track.Id);
        Assert.Equal("first", listed.Title);
        Assert.Equal(CommandRig.Stems, listed.Sources);
        Assert.True(listed.Complete);
        Assert.Equal(3, listed.NumChunks);
        Assert.Equal("file", listed.Kind);
        Assert.NotNull(listed.Used);

        var info = await _rig.Ok<LibraryInfoResult>("library.info", new { id = track.Id, peaks = true });
        Assert.Equal(track.Id, info.Track.Id);
        Assert.Null(info.Peaks); // none written yet

        _rig.App.Library.WritePeaks(track.Id, new StemSplitter.Core.Library.Peaks(3, new[] { -0.5, -0.25, -1 }, new[] { 0.5, 0.25, 1 }));
        info = await _rig.Ok<LibraryInfoResult>("library.info", new { id = track.Id, peaks = true });
        Assert.Equal(3, info.Peaks!.Buckets);
        Assert.Equal(new[] { 0.5, 0.25, 1 }, info.Peaks.Max);
        Assert.Null((await _rig.Ok<LibraryInfoResult>("library.info", new { id = track.Id })).Peaks); // only when asked for

        Assert.Equal(track.Id, (await _rig.Ok<DeleteResult>("library.delete", new { id = track.Id })).Id);
        Assert.Single((await _rig.Ok<LibraryListResult>("library.list")).Tracks);
        Assert.Contains("library list", await _rig.Fail("library.info", new { id = track.Id }));
        Assert.Contains("library list", await _rig.Fail("library.delete", new { id = track.Id }));
        Assert.Equal("A track id is needed.", await _rig.Fail("library.info"));
    }

    // ------------------------------------------------------------------------------------------ models

    [Fact]
    public async Task Models_list_and_install_report_what_the_store_says()
    {
        // The first-run manifest builds htdemucs from Meta's checkpoint (D7): not installed, and no install without consent.
        var fresh = Assert.Single((await _rig.Ok<ModelsListResult>("models.list")).Models);
        Assert.Equal(("htdemucs", false, true), (fresh.Id, fresh.Installed, fresh.IsDefault));
        Assert.Contains("agreement", await _rig.Fail("models.install", new { id = "htdemucs" }));

        // A manifest whose model needs no download.
        File.WriteAllText(Path.Combine(_rig.Temp, "data", "models", "manifest.json"), """
            {"format":1,"models":[{"id":"htdemucs","engine":"python","sources":["drums","bass","other","vocals"],
              "samplerate":44100,"channels":2,"segment_samples":343980,"license_note":"test"}]}
            """);
        var list = await _rig.Ok<ModelsListResult>("models.list");
        var model = Assert.Single(list.Models);
        Assert.Equal("htdemucs", model.Id);
        Assert.True(model.Installed);
        Assert.True(model.IsDefault);
        Assert.Equal(CommandRig.Stems, model.Sources);

        var progress = new List<CommandProgress>();
        var result = await _rig.Run("models.install", new { id = "htdemucs" }, new Inline(progress.Add));
        Assert.Null(CommandJson.ErrorOf(result));
        Assert.Equal("htdemucs is installed.", result.GetProperty("message").GetString());

        Assert.NotEmpty(await _rig.Fail("models.install", new { id = "no-such-model" }));
        Assert.Equal("A model id is needed.", await _rig.Fail("models.install"));
    }

    // ----------------------------------------------------------------------------------------- the player

    [Fact]
    public async Task Load_status_and_the_mixer_commands_drive_the_player()
    {
        Assert.Equal("Open a track first.", await _rig.Fail("stem.mute", new { stem = "bass", on = true }));
        Assert.Equal("Open a track first.", await _rig.Fail("seek", new { seconds = 1 }));
        var empty = await _rig.Ok<PlayerSnapshotWire>("status");
        Assert.Equal(PlayerStatus.Empty, empty.Status);

        var track = _rig.MakeTrack("song", samples: 441_000, chunk: 441_000);
        var loaded = await _rig.Ok<LoadResult>("load", new { id = track.Id });
        Assert.Equal(track.Id, loaded.Track.Id);
        Assert.Equal(10.0, loaded.Track.Duration);

        var status = await _rig.Ok<PlayerSnapshotWire>("status");
        Assert.Equal(PlayerStatus.Ready, status.Status);
        Assert.Equal(track.Id, status.Track!.Id);
        Assert.Equal(2, status.Track.Channels);
        Assert.Equal(0, status.Underruns);
        Assert.Equal(CommandRig.Stems, status.Stems.Select(s => s.Name));
        Assert.Equal(HardwareTier.Gpu, status.Tier);

        var muted = await _rig.Ok<MixerResult>("stem.mute", new { stem = "BASS", on = true }); // names are not case sensitive
        Assert.True(muted.Stems.Single(s => s.Name == "bass").Mute);
        var soloed = await _rig.Ok<MixerResult>("stem.solo", new { stem = "vocals", on = true });
        Assert.True(soloed.Stems.Single(s => s.Name == "vocals").Solo);
        var gained = await _rig.Ok<MixerResult>("stem.gain", new { stem = "drums", db = -6.5 });
        Assert.Equal(-6.5, gained.Stems.Single(s => s.Name == "drums").GainDb);
        Assert.Equal(-3, (await _rig.Ok<MixerResult>("master.gain", new { db = -3 })).MasterDb);

        Assert.Equal(-60, soloed.SoloOthersDb); // soft solo starts off
        Assert.Equal(-18, (await _rig.Ok<MixerResult>("solo.others", new { db = -18 })).SoloOthersDb);
        Assert.Equal(0, (await _rig.Ok<MixerResult>("solo.others", new { db = 12 })).SoloOthersDb); // clamped
        Assert.Equal(-18, (await _rig.Ok<MixerResult>("solo.others", new { db = -18 })).SoloOthersDb);
        Assert.Equal(-18, (await _rig.Ok<PlayerSnapshotWire>("status")).SoloOthersDb);

        var reset = await _rig.Ok<MixerResult>("mixer.reset");
        Assert.All(reset.Stems, s => { Assert.Equal(0, s.GainDb); Assert.False(s.Mute); Assert.False(s.Solo); });
        Assert.Equal(0, reset.MasterDb);
        Assert.Equal(-18, reset.SoloOthersDb); // a preference: Reset all keeps it

        var sought = await _rig.Ok<TransportResult>("seek", new { seconds = 4.0 });
        Assert.Equal(4.0, sought.Position, 0.01);
        Assert.Equal(PlayerStatus.Playing, (await _rig.Ok<TransportResult>("play")).Status);
        Assert.Equal(PlayerStatus.Paused, (await _rig.Ok<TransportResult>("pause")).Status);

        var levels = await _rig.Ok<LevelsResult>("levels");
        Assert.Equal(CommandRig.Stems, levels.Stems.Select(s => s.Name));
    }

    [Fact]
    public async Task Playback_transpose_sets_and_shows_the_transpose_and_the_status_carries_it()
    {
        var track = _rig.MakeTrack("song", samples: 441_000, chunk: 441_000);
        await _rig.Ok<LoadResult>("load", new { id = track.Id });
        Assert.Equal(0, (await _rig.Ok<PlaybackTransposeResult>("playback.transpose")).Semitones); // no value: shows it
        Assert.Equal(-1, (await _rig.Ok<PlaybackTransposeResult>("playback.transpose", new { semitones = -1 })).Semitones);
        Assert.Equal(-1, (await _rig.Ok<PlayerSnapshotWire>("status")).Transpose);
        Assert.Equal(-1, (await _rig.Ok<PlaybackTransposeResult>("playback.transpose")).Semitones);
        Assert.Contains("semitones", await _rig.Fail("playback.transpose", new { semitones = 7 }));
        Assert.Equal(-1, (await _rig.Ok<PlayerSnapshotWire>("status")).Transpose);
        Assert.Equal(0, (await _rig.Ok<PlaybackTransposeResult>("playback.transpose", new { semitones = 0 })).Semitones);
    }

    [Fact]
    public async Task A_stem_that_does_not_exist_names_the_ones_that_do()
    {
        await _rig.Ok<LoadResult>("load", new { id = _rig.MakeTrack().Id });
        string error = await _rig.Fail("stem.gain", new { stem = "kazoo", db = 0 });
        Assert.Contains("kazoo", error);
        Assert.Contains("drums, bass, other, vocals", error);
        Assert.Equal("A stem name is needed.", await _rig.Fail("stem.mute", new { on = true }));
        Assert.Equal("on or off is needed.", await _rig.Fail("stem.mute", new { stem = "bass" }));
    }

    [Fact]
    public async Task Load_says_what_is_wrong_with_what_it_was_given()
    {
        Assert.Contains("There is no file at", await _rig.Fail("load", new { path = Path.Combine(_rig.Temp, "nope.mp3") }));
        Assert.Equal("Give a file to open, or the id of a track in the library.", await _rig.Fail("load"));
        Assert.Contains("nope-htdemucs", await _rig.Fail("load", new { id = "nope-htdemucs" }));
    }

    [Fact]
    public void A_file_that_is_not_audio_is_described_as_a_sentence_for_the_person_who_dropped_it()
    {
        Assert.Equal("The file notes.txt is not a readable audio file (Invalid data found when processing input).",
            StemSplitter.Core.Commands.Handlers.LoadHandler.Readable(new StemSplitter.Core.Audio.AudioDecodeException("could not decode notes.txt: Invalid data found when processing input")));
        Assert.Equal("The file movie.mp4 is not a readable audio file (no audio stream in file).",
            StemSplitter.Core.Commands.Handlers.LoadHandler.Readable(new StemSplitter.Core.Audio.AudioDecodeException("could not decode movie.mp4: no audio stream in file")));
        Assert.Equal("The file hosts is not a readable audio file (Invalid data found when processing input).",
            StemSplitter.Core.Commands.Handlers.LoadHandler.Readable(new StemSplitter.Core.Audio.AudioDecodeException("could not decode hosts: /etc/hosts: Invalid data found when processing input")));
        Assert.Equal("something else", StemSplitter.Core.Commands.Handlers.LoadHandler.Readable(new StemSplitter.Core.Audio.AudioDecodeException("something else")));
    }

    // ---------------------------------------------------------------------------------- settings and seams

    [Fact]
    public async Task Settings_get_and_set_change_only_the_fields_given()
    {
        var start = await _rig.Ok<SettingsResult>("settings.get");
        Assert.False(start.KeepLiveStems);
        Assert.False(start.FirstRunDone);
        Assert.Null(start.OutputDevice);

        var set = await _rig.Ok<SettingsResult>("settings.set", new { keepLiveStems = true, inputDevice = "fake-in" });
        Assert.True(set.KeepLiveStems);
        Assert.Equal("fake-in", set.InputDevice);
        Assert.False(set.FirstRunDone); // not given, not changed

        var done = await _rig.Ok<SettingsResult>("settings.set", new { firstRunDone = true, outputDevice = "fake-out" });
        Assert.True(done.FirstRunDone);
        Assert.Equal("fake-out", done.OutputDevice);
        Assert.True(done.KeepLiveStems); // from before

        var cleared = await _rig.Ok<SettingsResult>("settings.set", new { inputDevice = "", outputDevice = "" });
        Assert.Null(cleared.InputDevice);
        Assert.Null(cleared.OutputDevice);
    }

    [Fact]
    public async Task Devices_list_shows_the_audio_engines_devices_by_kind()
    {
        var output = await _rig.Ok<DevicesResult>("devices.list");
        Assert.Equal(new DeviceInfo("fake-out", "Fake Output", true), Assert.Single(output.Devices));
        var input = await _rig.Ok<DevicesResult>("devices.list", new { kind = "input" });
        Assert.Equal("fake-in", Assert.Single(input.Devices).Id);
        Assert.Contains("kazoo", await _rig.Fail("devices.list", new { kind = "kazoo" }));
    }

    [Fact]
    public async Task Where_the_system_cannot_do_it_shell_reveal_and_permissions_request_say_so()
    {
        string file = Path.Combine(_rig.Temp, "x.txt");
        File.WriteAllText(file, "x");
        Assert.Equal("The file manager and browser are switched off in tests.", await _rig.Fail("shell.reveal", new { path = file }));
        Assert.Equal("Permission prompts are switched off in tests.", await _rig.Fail("permissions.request", new { kind = "microphone" }));
        Assert.Contains("systemAudio or microphone", await _rig.Fail("permissions.request", new { kind = "camera" }));
    }

    // ----------------------------------------------------------------------------------------- doctor, bench

    [Fact]
    public async Task Doctor_answers_in_sentences_and_says_how_to_fix_what_is_wrong()
    {
        var doctor = await _rig.Ok<DoctorResult>("doctor");
        Assert.True(doctor.Model.Ok);
        Assert.Equal("htdemucs", doctor.ModelId);
        Assert.Equal("python", doctor.Engine);
        Assert.Contains("htdemucs", doctor.Model.Summary);
        Assert.True(doctor.Audio.Ok);
        Assert.True(doctor.Library.Ok);
        Assert.Contains(_rig.App.Host.Get<StemSplitter.Core.Platform.IAppPaths>().LibraryRoot, doctor.Library.Summary);
        Assert.Contains(_rig.App.Host.Get<StemSplitter.Core.Platform.IAppPaths>().ControlEndpoint, doctor.Socket.Summary); // ctl.sock, or the pipe on Windows
        Assert.Equal(HardwareTier.Gpu, doctor.Tier);
        Assert.Contains("play a track while it is still being split", doctor.TierSentence);
        Assert.NotEmpty(doctor.FFmpeg.Summary);
        Assert.Equal(0, doctor.Underruns);
    }

    [Fact]
    public async Task Bench_runs_the_model_and_writes_its_report_where_asked_or_into_the_data_folder()
    {
        string folder = Path.Combine(_rig.Temp, "reports");
        var progress = new List<CommandProgress>();
        var result = await _rig.Run("bench", new { output = folder, seconds = 10.0, runs = 1 }, new Inline(progress.Add));
        Assert.Null(CommandJson.ErrorOf(result));
        string path = result.GetProperty("path").GetString()!;
        Assert.Equal(folder, Path.GetDirectoryName(path));
        Assert.Matches(@"bench-htdemucs-\d{8}-\d{6}\.json$", path);
        using var report = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal("htdemucs", report.RootElement.GetProperty("model").GetString());
        Assert.True(report.RootElement.GetProperty("windowCount").GetInt32() > 0); // the fake clock never moves, so no speed to look at
        Assert.NotEmpty(progress);

        string exact = Path.Combine(_rig.Temp, "mine.json");
        var again = await _rig.Ok<BenchResult>("bench", new { output = exact, seconds = 10.0, runs = 1 });
        Assert.Equal(exact, again.Path);

        var defaulted = await _rig.Ok<BenchResult>("bench", new { seconds = 10.0, runs = 1 });
        Assert.Equal(Path.Combine(_rig.Temp, "data", "bench"), Path.GetDirectoryName(defaulted.Path));

        Assert.Contains("at least 10 seconds", await _rig.Fail("bench", new { seconds = 2.0 }));
    }

    [Fact]
    public async Task Bench_report_writes_the_short_hardware_and_timing_report_a_tester_sends_back()
    {
        string share = Path.Combine(_rig.Temp, "sub", "share.json");
        var result = await _rig.Ok<BenchResult>("bench", new { output = Path.Combine(_rig.Temp, "full"), seconds = 10.0, runs = 1, report = share });

        Assert.Equal(share, result.SharePath);
        var line = File.ReadAllText(share).Trim();
        Assert.DoesNotContain('\n', line); // one line of JSON
        var read = StemSplitter.Core.Hardware.BenchmarkShareReport.FromJson(line)!;
        Assert.Equal("htdemucs", read.Model);
        Assert.Equal("macOS 15.0", read.Os);   // the fake host's fixed system details
        Assert.Equal("Test GPU", read.Gpu);
        Assert.NotNull(result.Share);
        Assert.StartsWith("mailto:?subject=", result.Share!.MailtoUrl); // no address is built in, so the To: line is blank
        Assert.Contains(line, result.Share.Body);
    }

    private sealed class Inline : IProgress<CommandProgress>
    {
        private readonly Action<CommandProgress> _handler;

        public Inline(Action<CommandProgress> handler) => _handler = handler;

        public void Report(CommandProgress value) => _handler(value);
    }
}
