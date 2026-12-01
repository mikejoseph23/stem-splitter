#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Buffers.Binary;
using System.Text.Json.Nodes;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Library;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Hosting;
using StemSplitter.Tests;

namespace StemSplitter.Hosting.Tests;

public class AppHostTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("stem-apphost").FullName;

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    private AppHost NewApp(AppHostOptions? options = null) => AppHost.Create(HostOptions.ForTests(_temp), options);

    private string SettingsFile => Path.Combine(_temp, "data", "settings.json");

    [Fact]
    public async Task Start_brings_up_the_worker_the_tier_and_the_player_and_leaves_the_audio_device_closed()
    {
        await using var app = NewApp();
        Assert.False(app.IsRunning);
        Assert.Equal(TierPolicy.Unmeasured, app.Tier);

        await app.StartAsync();
        await app.StartAsync(); // twice is the same as once

        Assert.True(app.IsRunning);
        Assert.Equal(PlayerStatus.Empty, app.Player.Current.Status);
        Assert.Equal(HardwareTier.Gpu, app.Tier.Tier); // a host built with fakes has no real clock to measure with
        Assert.True(app.Tier.PlayWhileSplitting);
        Assert.Equal(AudioEngineStatus.Closed, app.Host.Get<IAudioEngine>().Status); // the device opens when a track is played
        Assert.True(app.Jobs.WaitIdle(TimeSpan.FromSeconds(5)));
        Assert.Same(app.Player, app.Host.Get<StemPlayer>());
    }

    [Fact]
    public async Task A_given_tier_policy_replaces_measuring_and_reaches_the_player_snapshot()
    {
        var cpu = new TierPolicy(HardwareTier.Cpu, false, false, "split first", "no live");
        await using var app = NewApp(new AppHostOptions { TierPolicy = cpu });
        await app.StartAsync();
        Assert.Equal(cpu, app.Tier);
        Assert.Equal(HardwareTier.Cpu, app.Player.Current.Tier);
    }

    [Fact]
    public async Task Stop_flushes_settings_that_were_still_waiting_for_their_delayed_write()
    {
        var app = NewApp();
        await app.StartAsync();
        app.Settings.FirstRunDone = true;       // written after a delay...
        app.Player.SetMasterGain(-4);           // ...as is every mixer change
        Assert.False(File.Exists(SettingsFile));

        await app.StopAsync();                  // ...unless the app stops first
        var json = JsonNode.Parse(File.ReadAllText(SettingsFile))!;
        Assert.True((bool)json["firstRunDone"]!);
        Assert.Equal(-4, (double)json["mixer"]!["masterDb"]!);

        Assert.False(app.IsRunning);
        await app.StopAsync(); // a second stop does nothing
        await app.DisposeAsync();
    }

    [Fact]
    public async Task Stop_before_start_is_harmless_and_does_not_load_the_model()
    {
        var app = NewApp();
        await app.StopAsync();
        await app.DisposeAsync();
        Assert.False(Directory.Exists(Path.Combine(_temp, "library")) && Directory.GetFileSystemEntries(Path.Combine(_temp, "library")).Length > 0);
    }

    [Fact]
    public async Task Stopping_and_disposing_release_a_track_writer_lock()
    {
        var app = NewApp();
        await app.StartAsync();
        string source = Path.Combine(_temp, "song.bin");
        File.WriteAllText(source, "x");
        string id = StemLibrary.TrackIdForFile(source, "htdemucs");
        app.Library.CreateTrack(new NewTrack(id, "Song", "htdemucs", new[] { "drums", "bass" }, 5000, source, 1000));

        string lockFile = Path.Combine(_temp, "library", id, LibraryFormat.LockFile);
        Assert.True(File.Exists(lockFile)); // this process is the writer of a track with nothing separated yet

        await app.DisposeAsync();
        Assert.False(File.Exists(lockFile));
        Assert.True(File.Exists(Path.Combine(_temp, "library", id, LibraryFormat.MetaFile))); // the track itself stays
    }

    [Fact]
    public async Task Using_the_app_after_it_stopped_is_refused_cleanly()
    {
        var app = NewApp();
        await app.StartAsync();
        await app.StopAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => app.StartAsync());
        Assert.Throws<ObjectDisposedException>(() => app.Player.Play());
        await app.DisposeAsync();
    }

    // ----------------------------------------------------------------------------- with real ffmpeg

    /// <summary>A 16-bit stereo PCM WAV: left a ramp, right the same ramp inverted, so any slip between channels or samples shows.</summary>
    private static string WriteWav(string folder, int frames)
    {
        var pcm = new byte[frames * 4];
        for (int i = 0; i < frames; i++)
        {
            short left = (short)((i * 7 % 20000) - 10000);
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 4), left);
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 4 + 2), (short)-left);
        }
        var file = new byte[44 + pcm.Length];
        "RIFF"u8.CopyTo(file);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4), 36 + pcm.Length);
        "WAVEfmt "u8.CopyTo(file.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(22), 2);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(24), 44100);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(28), 44100 * 4);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(32), 4);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(34), 16);
        "data"u8.CopyTo(file.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(40), pcm.Length);
        pcm.CopyTo(file.AsSpan(44));
        string path = Path.Combine(folder, "ramp.wav");
        File.WriteAllBytes(path, file);
        return path;
    }

    [Slow]
    [Fact]
    public async Task A_real_file_is_decoded_separated_played_to_the_end_and_shut_down_cleanly()
    {
        const int frames = 25 * 44100; // 25 s: three chunks of 10 s
        string wav = WriteWav(_temp, frames);
        await using var app = NewApp();
        await app.StartAsync();
        var clock = app.Host.Get<ManualClock>();
        var audio = app.Host.Get<FakeAudioEngine>();

        var track = await app.Player.LoadFileAsync(wav);
        Assert.NotNull(track);
        Assert.Equal(frames, track!.NumSamples);
        Assert.Equal(4, track.Sources.Count);
        Assert.True(app.Jobs.WaitIdle(TimeSpan.FromSeconds(60)));
        Assert.True(app.Jobs.FlushEvents(TimeSpan.FromSeconds(10)));
        Assert.Equal(PlayerStatus.Ready, app.Player.Current.Status);

        app.Player.Play();
        var pcm = new List<float>();
        var buffer = new float[8192];
        for (int played = 0; played < frames;)
        {
            int step = Math.Min(11025, frames - played);
            clock.Advance(TimeSpan.FromTicks((long)Math.Round(step * 10_000_000.0 / 44100)));
            ((StemPlayer)app.Player).Pump();
            played += step;
            Assert.Equal(played, app.Player.Current.PositionSamples);
            int n;
            while ((n = audio.ReadRecordTap(buffer)) > 0) pcm.AddRange(buffer.Take(n * 2));
        }
        Assert.Equal(PlayerStatus.Ended, app.Player.Current.Status);

        // The fake model makes every stem a quarter of the mix, so the stems sum back to the file (within int16 and float rounding).
        Assert.Equal(frames * 2, pcm.Count);
        for (int i = 0; i < frames; i += 997)
        {
            short left = (short)((i * 7 % 20000) - 10000);
            Assert.InRange(pcm[i * 2], left / 32768f - 1e-3f, left / 32768f + 1e-3f);
            Assert.InRange(pcm[i * 2 + 1], -left / 32768f - 1e-3f, -left / 32768f + 1e-3f);
        }

        // Stop while playing: the device closes and the worker is done.
        app.Player.Play();
        Assert.Equal(AudioEngineStatus.Running, audio.Status);
        await app.StopAsync();
        Assert.Equal(AudioEngineStatus.Closed, audio.Status);
        Assert.False(File.Exists(Path.Combine(_temp, "library", track.Id, LibraryFormat.LockFile)));
    }
}
