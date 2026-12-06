#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using Ui = StemSplitter.ViewModels.Commands;
using UiState = StemSplitter.ViewModels.State;

namespace StemSplitter.Hosting.Tests;

/// <summary>
/// The view models read command results through their own record types (<c>UiCommandShapes.cs</c>). These run the real
/// commands and read them the way the UI does, through the UI's own <c>BusClient</c>, so a drift on either side fails here.
/// </summary>
public class UiShapeTests : IAsyncLifetime
{
    private CommandRig _rig = null!;
    private Ui.BusClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        _rig = await CommandRig.StartAsync();
        _client = new Ui.BusClient(_rig.Bus);
    }

    public async ValueTask DisposeAsync() => await _rig.DisposeAsync();

    private async Task<T> Read<T>(string name, object? args = null)
    {
        var outcome = await _client.RunAsync<T>(name, args);
        Assert.True(outcome.Ok, $"{name}: {outcome.Error}");
        return outcome.Value!;
    }

    [Fact]
    public async Task The_library_commands_read_as_the_UIs_track_and_peaks()
    {
        var track = _rig.MakeTrack("Song Title", samples: 441_000, chunk: 441_000);
        _rig.App.Library.WritePeaks(track.Id, new StemSplitter.Core.Library.Peaks(2, new[] { -1.0, -0.5 }, new[] { 1.0, 0.5 }));

        var list = await Read<Ui.LibraryListResult>("library.list");
        var listed = Assert.Single(list.Tracks);
        Assert.Equal(track.Id, listed.Id);
        Assert.Equal("Song Title", listed.Title);
        Assert.Equal(CommandRig.Stems, listed.Sources);
        Assert.Equal(441_000, listed.NumSamples);
        Assert.Equal(10.0, listed.Duration);
        Assert.Equal(441_000, listed.ChunkSamples);
        Assert.Equal(new[] { true }, listed.ChunksReady);
        Assert.True(listed.Complete);
        Assert.False(listed.IsCapture);
        Assert.NotNull(listed.LastUsed);

        var info = await Read<Ui.LibraryInfoResult>("library.info", new { id = track.Id, peaks = true });
        Assert.Equal(2, info.Peaks!.Buckets);
        Assert.Equal(new float[] { 1f, 0.5f }, info.Peaks.Max);
    }

    [Fact]
    public async Task Doctor_settings_and_devices_read_as_the_UIs_records()
    {
        var doctor = await Read<Ui.DoctorResult>("doctor");
        Assert.Equal(UiState.HardwareTier.Gpu, doctor.Tier);
        Assert.NotEmpty(doctor.TierSentence);
        Assert.Equal("python", doctor.Engine);
        Assert.Equal("htdemucs", doctor.ModelId);
        Assert.True(doctor.Model.Ok);
        Assert.True(doctor.Audio.Ok);
        Assert.NotEmpty(doctor.FFmpeg.Summary);

        await Read<Ui.UiSettings>("settings.set", new { firstRunDone = true, keepLiveStems = true });
        var settings = await Read<Ui.UiSettings>("settings.get");
        Assert.True(settings.FirstRunDone);
        Assert.True(settings.KeepLiveStems);
        Assert.Equal(new Ui.UiTrainerPlan(70, 5, 2, 100), settings.Trainer); // the trainer sheet opens on the saved plan

        var devices = await Read<Ui.DevicesResult>("devices.list", new { kind = "input" });
        Assert.Equal(new Ui.DeviceInfo("fake-in", "Fake Input", true), Assert.Single(devices.Devices));
    }

    [Fact]
    public async Task The_model_setup_reads_models_list_and_the_install_errors_code_as_the_UI_does()
    {
        // D8: the first-run manifest builds htdemucs from Meta's checkpoint, so the setup shows the consent step.
        var list = await Read<Ui.ModelsListInfo>("models.list");
        var model = Assert.Single(list.Models);
        // The manifest picks the entry for the OS the test runs on: Core ML on a Mac, ONNX Runtime on Windows and Linux.
        string engine = OperatingSystem.IsMacOS() ? "coreml" : "onnx";
        Assert.Equal(("htdemucs", engine, false, true), (model.Id, model.Engine, model.Installed, model.IsDefault));
        Assert.True(model.BuildsFromCheckpoint);
        Assert.Equal(StemSplitter.Core.Models.DefaultManifest.HtdemucsCheckpoint.Url, model.Source);
        Assert.Equal(84_141_911, model.DownloadBytes);
        Assert.Null(model.ConsentUtc);
        Assert.Null(model.InstalledUtc);

        var refused = await _client.RunAsync<Ui.ModelInstallInfo>("models.install", new { id = "htdemucs" });
        Assert.False(refused.Ok);
        Assert.Equal("consentRequired", refused.ErrorCode);
        Assert.Contains("needs your agreement", refused.Error);
    }

    [Fact]
    public async Task Status_reads_as_the_UIs_player_snapshot()
    {
        var track = _rig.MakeTrack("Song Title", samples: 441_000, chunk: 441_000);
        await Read<System.Text.Json.JsonElement>("load", new { id = track.Id });
        await Read<System.Text.Json.JsonElement>("stem.solo", new { stem = "bass", on = true });
        await Read<System.Text.Json.JsonElement>("master.gain", new { db = -2 });

        var snapshot = await Read<UiState.PlayerSnapshot>("status");
        Assert.Equal(UiState.PlayerStatus.Ready, snapshot.Status);
        Assert.Equal(UiState.PlayerMode.File, snapshot.Mode);
        Assert.Equal(10.0, snapshot.Duration);
        Assert.Equal("Song Title", snapshot.Track!.Title);
        Assert.Equal(CommandRig.Stems, snapshot.Stems.Select(s => s.Name));
        Assert.True(snapshot.Stems.Single(s => s.Name == "bass").Solo);
        Assert.Equal(-2, snapshot.MasterDb);
        Assert.Equal(UiState.HardwareTier.Gpu, snapshot.Tier);
        Assert.Null(snapshot.Live);
        Assert.False(snapshot.Recording.Active);
    }
}
