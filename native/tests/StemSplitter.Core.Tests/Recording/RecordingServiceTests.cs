#pragma warning disable xUnit1051
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Core.Recording;

namespace StemSplitter.Core.Tests.Recording;

internal sealed class FixedLatency : ILatencySource
{
    public LatencyReport Report { get; set; }
    public LatencyReport Read() => Report;
}

internal sealed class RecordingShell : IShellIntegration
{
    public Capability Availability { get; init; } = Capability.Yes;
    public List<string> Revealed { get; } = new();
    public Task RevealFileAsync(string path, CancellationToken ct = default) { Revealed.Add(path); return Task.CompletedTask; }
    public Task OpenUrlAsync(Uri url, CancellationToken ct = default) => Task.CompletedTask;
}

/// <summary>An ffmpeg that "converts" by creating the output file, or fails with a message.</summary>
internal sealed class Mp3Runner : IProcessRunner
{
    public int ExitCode { get; set; }
    public string Error { get; set; } = "";
    public List<ProcessSpec> Runs { get; } = new();

    public Task<ProcessResult> RunAsync(ProcessSpec spec, CancellationToken ct = default)
    {
        Runs.Add(spec);
        if (ExitCode == 0) File.WriteAllBytes(spec.Arguments[^1], new byte[] { 0xFF, 0xFB, 0x90 });
        return Task.FromResult(new ProcessResult(ExitCode, "", Error));
    }

    public IRunningProcess Start(ProcessSpec spec) => throw new NotSupportedException();
}

public class RecordingServiceTests : IDisposable
{
    private const int Sr = PlayerRig.SampleRate;

    private readonly PlayerRig _rig = new(chunkSamples: 1000);
    private readonly string _folder = Directory.CreateTempSubdirectory("recsvc").FullName;
    private readonly FixedLatency _latency = new();
    private readonly RecordingShell _shell = new();
    private readonly Mp3Runner _runner = new();
    private readonly Recorder _recorder;
    private readonly RecordingService _service;
    private readonly FakeToolLocator _tools = new();

    public RecordingServiceTests()
    {
        _recorder = new Recorder(_rig.Audio, _rig.Clock, new RecorderOptions { Folder = _folder, RunThread = false, TimeZone = TimeZoneInfo.Utc, MinFreeBytes = 0, BlockFrames = 1000 });
        _service = Build(_recorder);
    }

    private RecordingService Build(Recorder recorder, IToolLocator? tools = null) =>
        new(_rig.Player, recorder, _latency, new Mp3Converter(tools ?? _tools, _runner), _shell);

    public void Dispose()
    {
        _recorder.Dispose();
        _rig.Dispose();
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    private async Task<int> LoadAndPlayAsync(int length = 6000)
    {
        var (_, seed) = await _rig.LoadAsync(4, length);
        _rig.Jobs.WaitIdle();
        _rig.Player.Play();
        return seed;
    }

    // ---------------------------------------------------------------------------------------- the file

    [Fact]
    public async Task The_file_is_named_after_the_time_and_the_track_and_holds_what_played_after_start()
    {
        int seed = await LoadAndPlayAsync();
        _rig.Tick(700);
        string path = _service.Start();
        _rig.Tick(1500);
        var stopped = await _service.StopAsync();

        string title = _rig.Now.Track!.Title;
        Assert.Equal(Path.Combine(_folder, $"2026-01-01 00.00.00 {title}.wav"), path);
        Assert.Equal(path, stopped.Result.Path);
        Assert.Empty(stopped.Warnings);
        Assert.Null(stopped.Mp3Path);
        var wav = WavFile.Read(path);
        Assert.Equal(1500, wav.Frames);
        var expected = PlayerRig.Expected(seed, 700, 1500);
        for (int i = 0; i < expected.Length; i++)
            Assert.True(Math.Abs(expected[i] - WavWriter.FromInt24(wav.Samples[i])) <= PlayerRig.Tolerance, $"sample {i}");
    }

    [Fact]
    public async Task The_label_can_be_given_and_a_live_source_names_the_file_when_there_is_no_track()
    {
        await LoadAndPlayAsync();
        Assert.EndsWith(" Jam night.wav", _service.Start(label: "Jam night"));
        await _service.StopAsync();

        _rig.Player.SetLive(new PlayerLive("Some App", 8.6, false));
        Assert.EndsWith($" Some App.wav", _service.Start());
        await _service.StopAsync();
    }

    [Fact]
    public async Task Progress_and_the_end_reach_the_player_state()
    {
        await LoadAndPlayAsync(length: 3 * Sr);
        Assert.Equal(PlayerRecording.Idle, _rig.Now.Recording);

        string path = _service.Start();
        Assert.Equal(new PlayerRecording(true, path, 0), _rig.Now.Recording);

        for (int i = 0; i < 20; i++) { _rig.Tick(Sr / 10); _recorder.Pump(); }
        var during = _rig.Now.Recording;
        Assert.True(during.Active);
        Assert.InRange(during.Seconds, 1, 2);

        await _service.StopAsync();
        var after = _rig.Now.Recording;
        Assert.False(after.Active);
        Assert.Equal(path, after.Path);
        Assert.Equal(2.0, after.Seconds, 3);
        Assert.Null(after.Error);
        Assert.Contains(_rig.Seen, s => s.Recording.Active);
    }

    // ------------------------------------------------------------------------------------- alignment

    [Fact]
    public async Task Recording_with_monitoring_on_shifts_the_stems_by_the_latency_the_engine_reports_and_holds_the_input_open()
    {
        int seed = await LoadAndPlayAsync();
        var monitor = new InputMonitor(_rig.Player, new ScriptedPermissions(PermissionState.Granted));
        await monitor.SetAsync(new MonitorChange(On: true, GainDb: -6.0206));
        _latency.Report = new LatencyReport(0.004, 0.003, 0, true);
        int shift = (int)Math.Round(0.007 * Sr);

        _service.Start();
        _rig.Audio.PushInput(Enumerable.Range(0, 1000).SelectMany(f => new[] { RecorderRig.InputValue(f, 0), RecorderRig.InputValue(f, 1) }).ToArray());
        _rig.Tick(1000);
        _recorder.Pump();                                               // the recorder reads the gains as it goes: it has seen the monitor on
        await monitor.SetAsync(new MonitorChange(On: false));          // switched off mid-take
        Assert.Equal("fake-in", _rig.Audio.OpenConfig!.InputDeviceId);  // the input stays open until the take ends
        var stopped = await _service.StopAsync();

        Assert.True(stopped.Result.Aligned);
        Assert.Equal(shift, stopped.Result.Frames - 1000);
        Assert.Equal(7.0, stopped.Result.ShiftSeconds * 1000, 1);
        // The stems sit `shift` frames later than they were played; the input is where it was played.
        var wav = WavFile.Read(stopped.Result.Path);
        for (int i = 0; i < shift * 2; i++)
        {
            int wanted = WavWriter.ToInt24(RecorderRig.InputValue(i / 2, i % 2) * 0.5f);
            Assert.True(Math.Abs(wanted - wav.Samples[i]) <= 1, $"sample {i}: expected {wanted}, got {wav.Samples[i]}");
        }
        Assert.Null(_rig.Audio.OpenConfig!.InputDeviceId);              // released after the take
        Assert.False(_rig.Now.Monitor.On);
        _ = seed;
    }

    [Fact]
    public async Task A_latency_given_by_hand_replaces_the_reported_one_and_a_bad_one_is_refused()
    {
        await LoadAndPlayAsync();
        var monitor = new InputMonitor(_rig.Player, new ScriptedPermissions(PermissionState.Granted));
        await monitor.SetAsync(new MonitorChange(On: true));
        _latency.Report = new LatencyReport(0.5, 0.5, 0, true);

        _service.Start(latencyMs: 20);
        _rig.Tick(1000);
        var stopped = await _service.StopAsync();
        Assert.Equal(20.0, stopped.Result.ShiftSeconds * 1000, 1);
        Assert.DoesNotContain(stopped.Warnings, w => w.Contains("no input latency"));

        foreach (double bad in new[] { -1, 2001, double.NaN })
            Assert.Contains("between 0 and 2000", Assert.Throws<PlayerRefusedException>(() => _service.Start(latencyMs: bad)).Message);
    }

    [Fact]
    public async Task Without_monitoring_nothing_is_shifted_whatever_the_latency()
    {
        await LoadAndPlayAsync();
        _latency.Report = new LatencyReport(0.5, 0.5, 0, true);
        _service.Start();
        _rig.Tick(1000);
        var stopped = await _service.StopAsync();
        Assert.False(stopped.Result.Aligned);
        Assert.Equal(1000, stopped.Result.Frames);
    }

    // ------------------------------------------------------------------------------------- errors

    [Fact]
    public async Task A_recording_that_stops_by_itself_says_why_in_the_player_state_and_the_stop_result()
    {
        await LoadAndPlayAsync();
        using var recorder = new Recorder(_rig.Audio, _rig.Clock, new RecorderOptions { Folder = _folder, RunThread = false, TimeZone = TimeZoneInfo.Utc, MinFreeBytes = 0, BlockFrames = 1000 });
        var service = Build(recorder);
        string path = service.Start();
        _rig.Tick(1000);
        recorder.Pump();
        _rig.Audio.SimulateDeviceLost();
        recorder.Pump();

        var state = _rig.Now.Recording;
        Assert.False(state.Active);
        Assert.Equal(Recorder.DeviceLostSentence, state.Error);
        Assert.Equal(path, state.Path);
        Assert.Equal(1000 / (double)Sr, state.Seconds, 6);

        var stopped = await service.StopAsync();
        Assert.Contains(Recorder.DeviceLostSentence, stopped.Warnings);
        Assert.Equal(1000, WavFile.Read(path).Frames);
    }

    [Fact]
    public async Task Starting_twice_and_stopping_with_nothing_started_are_refused_in_plain_words()
    {
        await LoadAndPlayAsync();
        var none = await Assert.ThrowsAsync<PlayerRefusedException>(() => _service.StopAsync());
        Assert.Contains("Nothing is being recorded", none.Message);

        string path = _service.Start();
        var twice = Assert.Throws<PlayerRefusedException>(() => _service.Start());
        Assert.Contains(path, twice.Message);
    }

    [Fact]
    public async Task A_start_that_fails_releases_the_input_it_took_and_a_refused_second_start_leaves_the_first_alone()
    {
        await LoadAndPlayAsync();
        var monitor = new InputMonitor(_rig.Player, new ScriptedPermissions(PermissionState.Granted));
        await monitor.SetAsync(new MonitorChange(On: true));

        // A folder that cannot be made: the start fails after the input was held.
        string blocker = Path.Combine(_folder, "file");
        File.WriteAllText(blocker, "x");
        using var broken = new Recorder(_rig.Audio, _rig.Clock, new RecorderOptions { Folder = Path.Combine(blocker, "sub"), RunThread = false, MinFreeBytes = 0 });
        Assert.Throws<PlayerRefusedException>(() => Build(broken).Start());
        await monitor.SetAsync(new MonitorChange(On: false));
        Assert.Equal(PlayerStatus.Playing, _rig.Now.Status);                      // the input was let go: playing on without it
        Assert.Null(_rig.Audio.OpenConfig!.InputDeviceId);

        // A take that is running keeps its hold when a second start is refused.
        await monitor.SetAsync(new MonitorChange(On: true));
        _service.Start();
        Assert.Throws<PlayerRefusedException>(() => _service.Start());
        await monitor.SetAsync(new MonitorChange(On: false));
        Assert.Equal("fake-in", _rig.Audio.OpenConfig!.InputDeviceId);
        await _service.StopAsync();
        Assert.Null(_rig.Audio.OpenConfig!.InputDeviceId);
    }

    // ---------------------------------------------------------------------------- mp3 and reveal

    [Fact]
    public async Task An_mp3_copy_is_made_next_to_the_wav_and_the_wav_stays()
    {
        await LoadAndPlayAsync();
        string wav = _service.Start();
        _rig.Tick(500);
        var stopped = await _service.StopAsync(mp3: true);

        string mp3 = Path.ChangeExtension(wav, ".mp3");
        Assert.Equal(mp3, stopped.Mp3Path);
        Assert.True(File.Exists(mp3));
        Assert.True(File.Exists(wav));
        Assert.Empty(stopped.Warnings);
        var run = Assert.Single(_runner.Runs);
        Assert.Equal("/fake/bin/ffmpeg", run.FileName);
        Assert.Equal(wav, run.Arguments[run.Arguments.ToList().IndexOf("-i") + 1]);
        Assert.Contains("libmp3lame", run.Arguments);
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp"));
    }

    [Fact]
    public async Task A_failed_mp3_copy_keeps_the_wav_and_says_why()
    {
        await LoadAndPlayAsync();
        string wav = _service.Start();
        _rig.Tick(500);
        _runner.ExitCode = 1;
        _runner.Error = "Unknown encoder 'libmp3lame'";
        var stopped = await _service.StopAsync(mp3: true);

        Assert.Null(stopped.Mp3Path);
        Assert.True(File.Exists(wav));
        Assert.Equal(500, WavFile.Read(wav).Frames);
        Assert.Contains(stopped.Warnings, w => w.Contains("no MP3 encoder") && w.Contains("WAV file is saved"));
        Assert.Empty(Directory.GetFiles(_folder, "*.mp3"));
    }

    [Fact]
    public async Task Without_ffmpeg_the_mp3_is_skipped_with_the_install_hint_and_the_wav_stays()
    {
        await LoadAndPlayAsync();
        using var recorder = new Recorder(_rig.Audio, _rig.Clock, new RecorderOptions { Folder = _folder, RunThread = false, TimeZone = TimeZoneInfo.Utc, MinFreeBytes = 0 });
        var service = Build(recorder, FakeToolLocator.Missing("ffmpeg is not installed. Install it with brew install ffmpeg."));
        string wav = service.Start();
        _rig.Tick(300);
        var stopped = await service.StopAsync(mp3: true);

        Assert.Null(stopped.Mp3Path);
        Assert.Contains(stopped.Warnings, w => w.Contains("brew install ffmpeg"));
        Assert.True(File.Exists(wav));
        Assert.Empty(_runner.Runs);
    }

    [Fact]
    public async Task Reveal_shows_the_file_through_the_shell_and_says_when_it_cannot()
    {
        await LoadAndPlayAsync();
        string path = _service.Start();
        _rig.Tick(300);
        var stopped = await _service.StopAsync(reveal: true);
        Assert.Equal(new[] { path }, _shell.Revealed);
        Assert.Empty(stopped.Warnings);

        var noShell = new RecordingShell { Availability = Capability.No("Finder is not available.") };
        using var recorder = new Recorder(_rig.Audio, _rig.Clock, new RecorderOptions { Folder = _folder, RunThread = false, TimeZone = TimeZoneInfo.Utc, MinFreeBytes = 0 });
        var service = new RecordingService(_rig.Player, recorder, _latency, new Mp3Converter(_tools, _runner), noShell);
        service.Start();
        var again = await service.StopAsync(reveal: true);
        Assert.Contains("Finder is not available.", again.Warnings);
        Assert.Empty(noShell.Revealed);
    }
}
