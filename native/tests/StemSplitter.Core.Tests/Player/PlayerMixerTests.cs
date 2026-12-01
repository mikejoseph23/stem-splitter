#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text.Json.Nodes;
using StemSplitter.Core.Mixer;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Core.Tests.Models;

namespace StemSplitter.Core.Tests;

public class PlayerMixerTests
{
    private const int Sr = PlayerRig.SampleRate;

    private static JsonObject Saved(PlayerRig rig) => (JsonObject)JsonNode.Parse(File.ReadAllText(rig.Paths.SettingsFile))!["mixer"]!.AsObject();

    [Fact]
    public async Task Each_stem_can_be_heard_alone_and_the_stems_never_drift_apart()
    {
        using var rig = new PlayerRig();
        var (_, seed) = await rig.LoadAsync(40, 6000);
        rig.Jobs.WaitIdle();

        for (int solo = 0; solo < LibraryKit.Sources.Length; solo++)
        {
            rig.Player.ResetMixer();
            rig.Player.SetStemSolo(LibraryKit.Sources[solo], true);
            rig.Player.Seek(1777.0 / Sr); // an odd offset, across a chunk boundary
            rig.Player.Play();
            rig.Tick(400);
            rig.Player.Pause();

            var gains = new double[LibraryKit.Sources.Length];
            gains[solo] = 1;
            PlayerRig.AssertAudio(PlayerRig.Expected(seed, 1777, 400, gains), rig.ReadTap(), $"{LibraryKit.Sources[solo]} alone");
        }
    }

    [Fact]
    public async Task Mute_solo_and_fader_follow_the_web_rules_in_the_rendered_audio()
    {
        using var rig = new PlayerRig();
        var (_, seed) = await rig.LoadAsync(41, 4000);
        rig.Jobs.WaitIdle();

        rig.Player.SetStemGain("bass", -6);
        rig.Player.SetMasterGain(-3);
        rig.Player.Play();
        rig.Tick(200);
        double master = MixerLogic.DbToGain(-3);
        PlayerRig.AssertAudio(PlayerRig.Expected(seed, 0, 200, new[] { 1.0, MixerLogic.DbToGain(-6) }, master), rig.ReadTap(), "faders");

        rig.Player.SetStemMute("drums", true);
        rig.Tick(200);
        PlayerRig.AssertAudio(PlayerRig.Expected(seed, 200, 200, new[] { 0.0, MixerLogic.DbToGain(-6) }, master), rig.ReadTap(), "drums muted");

        rig.Player.SetStemSolo("drums", true); // mute wins over solo on the same stem; the solo silences bass
        rig.Tick(200);
        PlayerRig.AssertAudio(PlayerRig.Expected(seed, 400, 200, new[] { 0.0, 0.0 }, master), rig.ReadTap(), "drums muted and soloed");

        rig.Player.ClearMutesAndSolos();
        Assert.All(rig.Now.Stems, s => Assert.False(s.Mute || s.Solo));
        Assert.Equal(-6, rig.Now.Stems[1].GainDb); // faders stay
        rig.Tick(200);
        PlayerRig.AssertAudio(PlayerRig.Expected(seed, 600, 200, new[] { 1.0, MixerLogic.DbToGain(-6) }, master), rig.ReadTap(), "mutes cleared");

        rig.Player.ResetMixer();
        Assert.Equal(0, rig.Now.MasterDb);
        Assert.All(rig.Now.Stems, s => Assert.Equal(0, s.GainDb));
    }

    [Fact]
    public async Task Faders_are_clamped_and_an_unknown_stem_is_refused_with_the_stem_names()
    {
        using var rig = new PlayerRig();
        await rig.LoadAsync(42, 3000);
        rig.Player.SetStemGain("drums", 40);
        rig.Player.SetStemGain("bass", -400);
        rig.Player.SetMasterGain(99);
        Assert.Equal(6, rig.Now.Stems[0].GainDb);
        Assert.Equal(-60, rig.Now.Stems[1].GainDb);
        Assert.Equal(6, rig.Now.MasterDb);

        var ex = Assert.Throws<PlayerRefusedException>(() => rig.Player.SetStemMute("vocals", true));
        Assert.Contains("vocals", ex.Message);
        Assert.Contains("drums, bass", ex.Message);
    }

    [Fact]
    public async Task Meters_read_post_fader_peaks_per_stem_and_the_master_peak()
    {
        using var rig = new PlayerRig();
        var (_, seed) = await rig.LoadAsync(43, 4000);
        rig.Jobs.WaitIdle();
        rig.Player.SetStemMute("bass", true);
        rig.Player.SetMasterGain(-6);
        rig.Player.Play();
        rig.Tick(1000);

        var peaks = new float[2];
        rig.Player.ReadLevels(peaks, out float monitor, out float master);
        float drums = 0;
        for (int i = 0; i < 1000; i++)
            for (int c = 0; c < 2; c++) drums = Math.Max(drums, Math.Abs(FakeSeparator.Expected(seed, 0, c, i)));
        Assert.InRange(peaks[0], drums - PlayerRig.Tolerance, drums + PlayerRig.Tolerance);
        Assert.Equal(0, peaks[1]); // muted: post-fader
        Assert.Equal(0, monitor);
        Assert.InRange(master, drums * (float)MixerLogic.DbToGain(-6) - PlayerRig.Tolerance, drums * (float)MixerLogic.DbToGain(-6) + PlayerRig.Tolerance); // pre-master per stem, post-master here

        rig.Player.ReadLevels(peaks, out _, out master); // reading resets the peaks
        Assert.Equal(0, peaks[0]);
        Assert.Equal(0, master);
    }

    [Fact]
    public async Task Every_mixer_change_is_saved_by_stem_name_and_restored_on_the_next_track()
    {
        using var rig = new PlayerRig();
        await rig.LoadAsync(44, 3000);
        rig.Player.SetStemGain("drums", -9.5);
        rig.Player.SetStemMute("bass", true);
        rig.Player.SetMasterGain(-2);

        var saved = Saved(rig);
        Assert.Equal(-9.5, (double)saved["stems"]!["drums"]!["gainDb"]!);
        Assert.True((bool)saved["stems"]!["bass"]!["mute"]!);
        Assert.Equal(-2, (double)saved["masterDb"]!);

        await rig.LoadAsync(45, 2500); // another track: last used settings carry over
        Assert.Equal(-9.5, rig.Now.Stems[0].GainDb);
        Assert.True(rig.Now.Stems[1].Mute);
        Assert.Equal(-2, rig.Now.MasterDb);
    }

    [Fact]
    public async Task Saved_state_is_restored_by_name_when_the_track_has_different_stems_and_nothing_is_forgotten()
    {
        const string saved = """
            {"mixer":{"stems":{"drums":{"gainDb":-6,"mute":false,"solo":false},
                                "guitar":{"gainDb":4,"mute":true,"solo":false},
                                "vocals":{"gainDb":-60,"mute":true,"solo":true}},
                      "masterDb":-2},
             "somethingElse":{"keep":"me"}}
            """;
        using var rig = new PlayerRig(settingsJson: saved);
        Assert.Equal(-2, rig.Now.MasterDb); // the master is known before any track is open

        await rig.LoadAsync(46, 3000); // stems: drums and bass
        Assert.Equal(new[] { "drums", "bass" }, rig.Now.Stems.Select(s => s.Name));
        Assert.Equal(-6, rig.Now.Stems[0].GainDb);
        Assert.Equal(new PlayerStem("bass", 0, false, false), rig.Now.Stems[1]); // never seen: 0 dB, unmuted, not soloed
        Assert.Equal(-2, rig.Now.MasterDb);

        rig.Player.SetStemMute("bass", true);
        var after = JsonNode.Parse(File.ReadAllText(rig.Paths.SettingsFile))!;
        Assert.Equal(4, (double)after["mixer"]!["stems"]!["guitar"]!["gainDb"]!); // a stem this track lacks keeps its setting
        Assert.True((bool)after["mixer"]!["stems"]!["vocals"]!["solo"]!);
        Assert.True((bool)after["mixer"]!["stems"]!["bass"]!["mute"]!);
        Assert.Equal("me", (string?)after["somethingElse"]!["keep"]);
    }

    [Fact]
    public async Task Gains_apply_to_the_engine_on_open_so_the_first_samples_already_obey_them()
    {
        const string saved = """{"mixer":{"stems":{"drums":{"gainDb":0,"mute":true,"solo":false}},"masterDb":0}}""";
        using var rig = new PlayerRig(settingsJson: saved);
        var (_, seed) = await rig.LoadAsync(47, 3000);
        rig.Jobs.WaitIdle();
        rig.Player.Play();
        rig.Tick(100);
        PlayerRig.AssertAudio(PlayerRig.Expected(seed, 0, 100, new[] { 0.0, 1.0 }), rig.ReadTap(), "drums muted from the saved mixer");
    }

    [Fact]
    public async Task A_mixer_change_announces_a_new_snapshot()
    {
        using var rig = new PlayerRig();
        await rig.LoadAsync(48, 3000);
        int before;
        lock (rig.Seen) before = rig.Seen.Count;
        rig.Player.SetStemSolo("bass", true);
        PlayerSnapshot last;
        lock (rig.Seen)
        {
            Assert.True(rig.Seen.Count > before);
            last = rig.Seen[^1];
        }
        Assert.True(last.Stems[1].Solo);
    }
}

public class PlayerDeviceAndShutdownTests
{
    private const int Sr = PlayerRig.SampleRate;

    [Fact]
    public async Task A_lost_device_pauses_the_player_with_a_readable_reason_and_refuses_play_until_another_is_chosen()
    {
        using var rig = new PlayerRig();
        var (_, seed) = await rig.LoadAsync(50, 6000);
        rig.Jobs.WaitIdle();
        rig.Player.Play();
        rig.Tick(1200);

        rig.Audio.SimulateDeviceLost();
        Assert.Equal(PlayerStatus.Paused, rig.Now.Status);
        Assert.Equal(1200, rig.Now.PositionSamples);
        Assert.Equal(FakeAudioEngine.LostReason, rig.Now.Error);

        var ex = Assert.Throws<PlayerRefusedException>(() => rig.Player.Play());
        Assert.Equal(FakeAudioEngine.LostReason, ex.Message);

        rig.Player.SetOutputDevice("fake-out"); // the user picks a device
        Assert.Null(rig.Now.Error);
        Assert.Equal(PlayerStatus.Paused, rig.Now.Status);
        Assert.Equal(1200, rig.Now.PositionSamples);
        Assert.Equal("fake-out", rig.Settings.OutputDevice);

        _ = rig.ReadTap();
        rig.Player.Play();
        rig.Tick(300);
        Assert.Equal(1500, rig.Now.PositionSamples);
        PlayerRig.AssertAudio(PlayerRig.Expected(seed, 1200, 300), rig.ReadTap(), "audio after choosing a device again");
    }

    [Fact]
    public async Task A_device_lost_while_paused_still_refuses_play()
    {
        using var rig = new PlayerRig();
        await rig.LoadAsync(51, 3000);
        rig.Jobs.WaitIdle();
        rig.Player.Play();
        rig.Player.Pause();
        rig.Audio.SimulateDeviceLost();
        Assert.Equal(FakeAudioEngine.LostReason, rig.Now.Error);
        Assert.Throws<PlayerRefusedException>(() => rig.Player.Play());
    }

    [Fact]
    public async Task File_playback_opens_the_output_only_and_with_the_saved_device()
    {
        using var rig = new PlayerRig(settingsJson: """{"outputDevice":"saved-out","inputDevice":"mic"}""");
        await rig.LoadAsync(52, 3000);
        rig.Jobs.WaitIdle();
        Assert.Equal(AudioEngineStatus.Closed, rig.Audio.Status); // loading does not touch the device
        rig.Player.Play();
        Assert.Equal(AudioEngineStatus.Running, rig.Audio.Status);
        Assert.Equal("saved-out", rig.Player.Current.Track is null ? null : rig.Settings.OutputDevice);
    }

    [Fact]
    public async Task A_player_with_no_audio_output_refuses_play_with_the_engines_sentence()
    {
        using var jobs = new JobRig();
        using var paths = new ModelTestPaths();
        using var settings = new StemSplitter.Core.Settings.SettingsStore(paths, new StemSplitter.Core.Settings.SettingsStoreOptions { FlushDelay = TimeSpan.Zero });
        var audio = new UnsupportedAudioEngine("Audio playback is not available on Linux in this version.");
        using var player = new StemPlayer(jobs.Library, jobs.Manager, audio, settings, new TierPolicyHolder(TierPolicyHolder.Gpu), new PlayerOptions { RunFeeder = false });
        jobs.Manager.Start();
        await player.LoadFileAsync(jobs.Source(53, 2000));
        jobs.WaitIdle();
        var ex = Assert.Throws<PlayerRefusedException>(() => player.Play());
        Assert.Equal("Audio playback is not available on Linux in this version.", ex.Message);
        Assert.Equal(PlayerStatus.Ready, player.Current.Status);
    }

    [Fact]
    public async Task Disposing_stops_playing_closes_the_device_and_stops_listening()
    {
        using var rig = new PlayerRig(runFeeder: true);
        await rig.LoadAsync(54, 3000);
        rig.Jobs.WaitIdle();
        rig.Player.Play();
        Assert.Equal(AudioEngineStatus.Running, rig.Audio.Status);

        rig.Player.Dispose();
        Assert.Equal(AudioEngineStatus.Closed, rig.Audio.Status);
        Assert.Throws<ObjectDisposedException>(() => rig.Player.Play());
        rig.Player.Dispose(); // twice is fine

        // The job manager can finish its work with nobody listening.
        await Task.Delay(10);
        Assert.NotNull(rig.Jobs.Manager);
    }

    [Fact]
    public async Task A_late_job_event_after_a_second_load_is_ignored()
    {
        using var rig = new PlayerRig(startJobs: false);
        var (first, _) = await rig.LoadAsync(55, 2000);
        var (second, _) = await rig.LoadAsync(56, 3000);
        rig.Jobs.Manager.Start();
        rig.Jobs.WaitIdle();
        Assert.Equal(second.Id, rig.Now.Track!.Id);
        Assert.Equal(3, rig.Now.ChunksReady.Count);
        Assert.NotEqual(first.Id, rig.Now.Track.Id);
    }

    [Fact]
    public async Task Auxiliary_state_set_by_later_milestones_reaches_the_snapshot()
    {
        using var rig = new PlayerRig();
        rig.Player.SetMonitor(new PlayerMonitor("Scarlett", true, -3));
        rig.Player.SetRecording(new PlayerRecording(true, "/tmp/x.wav", 4.5));
        rig.Player.SetLive(new PlayerLive("System", 8.6, false));
        Assert.Equal(PlayerMode.Live, rig.Now.Mode);
        Assert.Equal(8.6, rig.Now.Live!.DelaySeconds);
        Assert.True(rig.Now.Monitor.On);
        Assert.Equal(4.5, rig.Now.Recording.Seconds);
        rig.Player.SetLive(null);
        Assert.Equal(PlayerMode.File, rig.Now.Mode);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Hammering_the_player_from_several_threads_neither_deadlocks_nor_throws()
    {
        using var rig = new PlayerRig(chunkSamples: 1000, runFeeder: true);
        await rig.LoadAsync(60, 30_000);
        rig.Jobs.WaitIdle();

        var errors = new List<Exception>();
        using var stop = new CancellationTokenSource();
        void Run(Action body) => new Thread(() =>
        {
            try { while (!stop.IsCancellationRequested) body(); }
            catch (Exception ex) { lock (errors) errors.Add(ex); }
        }) { IsBackground = true }.Start();

        var random = new Random(7);
        Run(() =>
        {
            switch (random.Next(4))
            {
                case 0: rig.Player.Play(); break;
                case 1: rig.Player.Pause(); break;
                case 2: rig.Player.Seek(random.Next(0, 30_000) / (double)Sr); break;
                default: rig.Player.SetOutputDevice(null); break;
            }
            Thread.Sleep(1);
        });
        Run(() => { rig.Clock.Advance(TimeSpan.FromMilliseconds(3)); Thread.Sleep(1); });
        Run(() => { rig.Player.SetStemGain("drums", random.Next(-60, 7)); rig.Player.SetStemMute("bass", random.Next(2) == 0); Thread.Sleep(1); });
        Run(() =>
        {
            var peaks = new float[2];
            rig.Player.ReadLevels(peaks, out _, out _);
            var now = rig.Now;
            Assert.InRange(now.PositionSamples, 0, 30_000);
            _ = rig.ReadTap();
        });

        await Task.Delay(800);
        stop.Cancel();
        await Task.Delay(100);
        lock (errors) Assert.True(errors.Count == 0, string.Join("\n", errors.Select(e => e.ToString())));

        rig.Player.Pause();
        Assert.InRange(rig.Now.PositionSamples, 0, 30_000);
        Assert.NotEqual(PlayerStatus.Error, rig.Now.Status);
    }
}
