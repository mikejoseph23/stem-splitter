#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Buffers.Binary;
using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Library;
using StemSplitter.Core.Live;
using StemSplitter.Core.Platform;

namespace StemSplitter.Hosting.Tests;

/// <summary>A crash leaves <c>.live-*</c> folders behind; a running capture is finished when the host stops.</summary>
public class LiveLifecycleTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("stem-livelife").FullName;

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    private string Library => Path.Combine(_temp, "library");

    /// <summary>The folder a crash leaves: <paramref name="frames"/> of stems and mix, notes, a WAV header of zeros.</summary>
    private string CrashedFolder(string id, int frames, bool notes = true)
    {
        string folder = Path.Combine(Library, LiveSessionFolder.Prefix + id);
        Directory.CreateDirectory(folder);
        var stems = new byte[frames * 8 * 2];
        for (int i = 0; i < frames * 8; i++) BinaryPrimitives.WriteInt16LittleEndian(stems.AsSpan(i * 2), (short)(i % 5000));
        File.WriteAllBytes(Path.Combine(folder, LiveSessionFolder.StemsFile), stems);
        var wav = new byte[44 + frames * 4];
        "RIFF"u8.CopyTo(wav);
        File.WriteAllBytes(Path.Combine(folder, LiveSessionFolder.SourceFile), wav);
        if (notes)
            File.WriteAllText(Path.Combine(folder, LiveSessionFolder.MetaFile),
                JsonSerializer.Serialize(new LiveSessionMeta("Crashed Source 2026-12-01 09.00", "htdemucs", FakeWindowModelSources, 44100)));
        return folder;
    }

    private static readonly string[] FakeWindowModelSources = { "drums", "bass", "other", "vocals" };

    [Fact]
    public async Task Starting_the_host_recovers_a_long_enough_folder_and_removes_the_rest()
    {
        string good = CrashedFolder("live00aa00aa00aa-htdemucs", frames: 12 * 44100);
        string tooShort = CrashedFolder("live00bb00bb00bb-htdemucs", frames: 2 * 44100);
        string noNotes = CrashedFolder("live00cc00cc00cc-htdemucs", frames: 30 * 44100, notes: false);

        await using var app = AppHost.Create(HostOptions.ForTests(_temp));
        await app.StartAsync();
        await app.LiveRecovery;

        Assert.False(Directory.Exists(good));
        Assert.False(Directory.Exists(tooShort));
        Assert.False(Directory.Exists(noNotes));
        var tracks = app.Library.List();
        var recovered = Assert.Single(tracks);
        Assert.Equal("live00aa00aa00aa-htdemucs", recovered.Id);
        Assert.Equal(TrackKind.Capture, recovered.Kind);
        Assert.True(recovered.Complete);
        Assert.Equal("Crashed Source 2026-12-01 09.00 (recovered)", recovered.Title);
    }

    [Fact]
    public async Task A_host_with_no_leftovers_starts_as_before()
    {
        await using var app = AppHost.Create(HostOptions.ForTests(_temp));
        await app.StartAsync();
        await app.LiveRecovery;
        Assert.Empty(app.Library.List());
    }

    [Fact]
    public async Task Starting_the_host_asks_the_capture_provider_to_remove_what_an_earlier_run_left_in_the_os()
    {
        await using var app = AppHost.Create(HostOptions.ForTests(_temp) with { FakeCaptureSources = true });
        await app.StartAsync();
        await app.LiveRecovery;
        Assert.Equal(1, app.Host.Get<FakeCaptureProvider>().ReapCalls);
    }

    [Fact]
    public async Task Stopping_the_host_ends_a_running_capture_and_keeps_a_session_that_keeps_its_stems()
    {
        var app = AppHost.Create(HostOptions.ForTests(_temp) with { FakeCaptureSources = true });
        await app.StartAsync();
        var provider = app.Host.Get<FakeCaptureProvider>();
        var started = JsonSerializer.Deserialize<CaptureStartResult>(
            await app.Commands.ExecuteAsync("capture.start", JsonSerializer.SerializeToElement(new { app = "Tone Player", keepStems = true }, CommandJson.Options), null, default),
            CommandJson.Options);
        Assert.True(started!.KeepingStems);
        app.Host.Get<ManualClock>().Advance(TimeSpan.FromSeconds(2));
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (app.Player.Current.Live!.SecondsCaptured < 1.9)
        {
            Assert.True(DateTime.UtcNow < deadline, "the capture pump never read the audio that arrived");
            await Task.Delay(10);
        }

        await app.StopAsync();

        Assert.False(app.Host.Get<CaptureController>().IsLive);
        Assert.True(provider.LastOpened!.Disposed); // the original is audible again
        var kept = Assert.Single(app.Library.List());
        Assert.Equal(TrackKind.Capture, kept.Kind);
        Assert.Empty(Directory.GetDirectories(Library, ".live-*")); // nothing left for the next start to clean up
        await app.DisposeAsync();
    }
}
