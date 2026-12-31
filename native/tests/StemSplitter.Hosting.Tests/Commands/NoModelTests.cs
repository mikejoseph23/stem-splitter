#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Jobs;
using StemSplitter.Core.Library;
using StemSplitter.Core.Player;
using StemSplitter.Tests;

namespace StemSplitter.Hosting.Tests;

/// <summary>A host with no model installed still starts, and does everything that does not need the model.</summary>
public class NoModelTests : IAsyncLifetime
{
    private CommandRig _rig = null!;

    public async ValueTask InitializeAsync() => _rig = await CommandRig.StartAsync(noModel: true);

    public async ValueTask DisposeAsync() => await _rig.DisposeAsync();

    [Fact]
    public void The_host_started_and_knows_why_it_has_no_model()
    {
        Assert.True(_rig.App.IsRunning);
        Assert.Equal(EngineException.ModelNotSetUpSentence, _rig.App.ModelProblem);
    }

    [Fact]
    public async Task It_lists_opens_and_plays_tracks_that_are_already_separated()
    {
        var track = _rig.MakeTrack("song", samples: 441_000, chunk: 441_000);
        Assert.Single((await _rig.Ok<LibraryListResult>("library.list")).Tracks);
        Assert.Equal(track.Id, (await _rig.Ok<LibraryInfoResult>("library.info", new { id = track.Id })).Track.Id);

        await _rig.Ok<LoadResult>("load", new { id = track.Id });
        Assert.Equal(PlayerStatus.Ready, (await _rig.Ok<PlayerSnapshotWire>("status")).Status);
        Assert.Equal(PlayerStatus.Playing, (await _rig.Ok<TransportResult>("play")).Status);
        await _rig.Ok<MixerResult>("stem.mute", new { stem = "drums", on = true });
        await _rig.Ok<TransportResult>("pause");
    }

    [Fact]
    public async Task Opening_the_same_file_again_finds_the_finished_track_without_the_model()
    {
        // A file that was separated before: its track is in the library, so opening the file needs no model.
        var track = _rig.MakeTrack("song", samples: 3000, chunk: 1000);
        string source = _rig.App.Library.SourcePath(track.Id);
        var info = _rig.App.Jobs.Submit(source);
        Assert.Equal(track.Id, info.Id);
        Assert.True(info.Complete);
    }

    [Fact]
    public async Task A_job_that_needs_the_model_fails_as_an_error_event_for_that_track_with_the_reason()
    {
        var events = new List<JobEvent>();
        using var subscription = _rig.App.Jobs.Subscribe(null, e => { lock (events) events.Add(e); });
        string source = Path.Combine(_rig.Temp, "new-song.bin");
        File.WriteAllText(source, "never separated");
        string id = StemLibrary.TrackIdForFile(source, "htdemucs");

        var thrown = Assert.Throws<EngineException>(() => _rig.App.Jobs.Submit(source));
        Assert.True(_rig.App.Jobs.FlushEvents(TimeSpan.FromSeconds(10)));

        JobEvent error;
        lock (events) error = Assert.Single(events, e => e.TrackId == id);
        Assert.Equal(JobEventType.Error, error.Type);
        Assert.Equal(thrown.Message, error.Message);
        Assert.Equal(EngineException.ModelNotSetUpSentence, error.Message);
        Assert.Equal(JobState.Error, _rig.App.Jobs.Status(id).State);
        Assert.True(_rig.App.IsRunning); // and the host carries on

        // The same sentence comes back through the commands that start a job.
        Assert.Equal(thrown.Message, await _rig.Fail("split", new { input = source, outputDir = Path.Combine(_rig.Temp, "out") }));
        Assert.Equal(thrown.Message, await _rig.Fail("load", new { path = source }));

        // With a code for the window, and the technical reason for the command line.
        var result = await _rig.Run("load", new { path = source });
        Assert.Equal(EngineException.ModelNotSetUpCode, CommandJson.ErrorCodeOf(result));
        Assert.Contains("models install htdemucs", CommandJson.ErrorDetailOf(result));
    }

    [Fact]
    public async Task Live_audio_is_refused_with_the_same_sentence()
    {
        var sources = await _rig.Run("capture.sources");
        Assert.Contains(EngineException.ModelNotSetUpSentence, sources.EnumerateObject().Where(p => p.Value.ValueKind == System.Text.Json.JsonValueKind.String).Select(p => p.Value.GetString()));
    }

    [Slow] // decodes a real file with the user's ffmpeg
    [Fact]
    public async Task An_unfinished_track_from_an_earlier_run_fails_on_its_own_when_resumed()
    {
        string source = Path.Combine(_rig.Temp, "half.wav");
        File.WriteAllBytes(source, SilentWav(seconds: 3));
        string id = StemLibrary.TrackIdForFile(source, "htdemucs");
        _rig.App.Library.CreateTrack(new NewTrack(id, "half", "htdemucs", CommandRig.Stems, 3 * 44100, source, 1000));
        _rig.App.Library.ReleaseWriter(id);

        // Opening it decodes the file and queues the rest of the work; the worker then finds there is no model.
        await _rig.Ok<LoadResult>("load", new { id });
        Assert.True(_rig.App.Jobs.WaitIdle(TimeSpan.FromSeconds(30)));
        Assert.True(_rig.App.Jobs.FlushEvents(TimeSpan.FromSeconds(10)));
        var status = _rig.App.Jobs.Status(id);
        Assert.Equal(JobState.Error, status.State);
        Assert.Equal(EngineException.ModelNotSetUpSentence, status.Error);
        Assert.Equal(EngineException.ModelNotSetUpSentence, (await _rig.Ok<PlayerSnapshotWire>("status")).Error);
    }

    private static byte[] SilentWav(int seconds)
    {
        int bytes = seconds * 44100 * 4;
        var file = new byte[44 + bytes];
        "RIFF"u8.CopyTo(file);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4), 36 + bytes);
        "WAVEfmt "u8.CopyTo(file.AsSpan(8));
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(16), 16);
        System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(20), 1);
        System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(22), 2);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(24), 44100);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(28), 44100 * 4);
        System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(32), 4);
        System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(34), 16);
        "data"u8.CopyTo(file.AsSpan(36));
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(40), bytes);
        return file;
    }

    [Fact]
    public async Task Doctor_and_models_commands_still_answer()
    {
        var doctor = await _rig.Ok<DoctorResult>("doctor");
        Assert.False(doctor.Model.Ok);
        Assert.Contains("not installed", doctor.Model.Summary);
        Assert.NotNull(doctor.Model.Fix);
        Assert.True(doctor.FFmpeg.Summary.Length > 0);

        Assert.Single((await _rig.Ok<ModelsListResult>("models.list")).Models);
        // The first-run manifest builds htdemucs from Meta's checkpoint (D7); without a recorded yes the store refuses.
        Assert.Contains("agreement", CommandJson.ErrorOf(await _rig.Run("models.install", new { id = "htdemucs" })));
    }
}
