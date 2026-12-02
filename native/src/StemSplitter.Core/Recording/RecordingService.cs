using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Mixer;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;

namespace StemSplitter.Core.Recording;

/// <summary>What <see cref="IRecordingControl.StopAsync"/> returns.</summary>
/// <param name="Result">The recording that ended.</param>
/// <param name="Mp3Path">The MP3 copy, or null when none was asked for or it could not be made.</param>
/// <param name="Warnings">Sentences the user should see: why it stopped early, the alignment caveat, an MP3 or reveal failure.</param>
public sealed record RecordingStopped(RecordingResult Result, string? Mp3Path, IReadOnlyList<string> Warnings);

/// <summary>Recording as the commands see it.</summary>
public interface IRecordingControl
{
    /// <summary>The recording part of the player state.</summary>
    PlayerRecording Current { get; }

    /// <summary>
    /// Starts recording what the player plays (and, when monitoring is on, the input, lined up with the stems). Returns the
    /// file's path.
    /// </summary>
    /// <param name="label">Goes in the file name after the time; the track title or the live source by default.</param>
    /// <param name="latencyMs">The delay between the music and the performance in milliseconds, instead of the one the audio system reports.</param>
    /// <exception cref="PlayerRefusedException">Already recording, no room, or the files cannot be made.</exception>
    string Start(string? label = null, double? latencyMs = null);

    /// <summary>Stops, optionally makes an MP3 copy and shows the file in the file manager.</summary>
    /// <exception cref="PlayerRefusedException">Nothing has been recorded.</exception>
    Task<RecordingStopped> StopAsync(bool mp3 = false, bool reveal = false, CancellationToken ct = default);
}

/// <summary>
/// Ties the <see cref="Recorder"/> to the player: names the file after what is playing, works out the alignment from the
/// monitor state and the engine's latency, keeps the input open for the length of a recording that began with monitoring
/// on, and puts progress and errors into the player's snapshot (<see cref="PlayerSnapshot.Recording"/>).
/// </summary>
public sealed class RecordingService : IRecordingControl, IDisposable
{
    private readonly StemPlayer _player;
    private readonly Recorder _recorder;
    private readonly ILatencySource _latency;
    private readonly Mp3Converter _mp3;
    private readonly IShellIntegration _shell;
    private readonly ILogger _log;

    /// <summary>Builds the service and listens to the recorder.</summary>
    public RecordingService(
        StemPlayer player,
        Recorder recorder,
        ILatencySource latency,
        Mp3Converter mp3,
        IShellIntegration shell,
        ILogger<RecordingService>? logger = null)
    {
        _player = player;
        _recorder = recorder;
        _latency = latency;
        _mp3 = mp3;
        _shell = shell;
        _log = logger ?? NullLogger<RecordingService>.Instance;
        _recorder.Changed += OnProgress;
    }

    /// <inheritdoc />
    public PlayerRecording Current => _player.Current.Recording;

    /// <inheritdoc />
    public string Start(string? label = null, double? latencyMs = null)
    {
        if (latencyMs is { } ms && (!double.IsFinite(ms) || ms < 0 || ms > 2000))
            throw new PlayerRefusedException("The latency must be between 0 and 2000 milliseconds.");

        // Checked here as well as in the recorder: a refused second start must not touch the input the first one holds.
        if (_recorder.IsRecording) throw new PlayerRefusedException($"Already recording to {_recorder.Path}.");

        var snapshot = _player.Current;
        string name = !string.IsNullOrWhiteSpace(label) ? label
            : snapshot.Live?.Source ?? snapshot.Track?.Title ?? "Recording";
        bool align = snapshot.Monitor.On;

        var report = _latency.Read();
        if (latencyMs is { } given) report = new LatencyReport(0, given / 1000.0, report.MonitorPathSeconds, report.SharedDevice);

        if (align) _player.HoldInput(true);
        try
        {
            return _recorder.Start(new RecordRequest(name, align, report, Gains));
        }
        catch (RecordingException ex)
        {
            if (align) _player.HoldInput(false);
            throw new PlayerRefusedException(ex.Message, ex);
        }
    }

    /// <inheritdoc />
    public async Task<RecordingStopped> StopAsync(bool mp3 = false, bool reveal = false, CancellationToken ct = default)
    {
        RecordingResult result;
        try { result = _recorder.Stop(); }
        catch (RecordingException ex) { throw new PlayerRefusedException("Nothing is being recorded. Start with `record start`.", ex); }

        var warnings = new List<string>();
        if (result.Error is not null) warnings.Add(result.Error);
        if (result.Note is not null) warnings.Add(result.Note);

        string? mp3Path = null;
        if (mp3)
        {
            var outcome = await _mp3.ConvertAsync(result.Path, ct).ConfigureAwait(false);
            mp3Path = outcome.Path;
            if (outcome.Error is not null) warnings.Add(outcome.Error);
        }

        if (reveal)
        {
            if (!_shell.Availability.Supported) warnings.Add(_shell.Availability.Reason ?? "The file manager is not available here.");
            else
            {
                try { await _shell.RevealFileAsync(result.Path, ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    warnings.Add($"The file could not be shown in the file manager: {ex.Message}");
                }
            }
        }
        return new RecordingStopped(result, mp3Path, warnings);
    }

    /// <summary>Stops listening to the recorder. The recorder itself completes a running recording when it is disposed.</summary>
    public void Dispose() => _recorder.Changed -= OnProgress;

    private RecordingGains Gains()
    {
        var s = _player.Current;
        return new RecordingGains(
            (float)MixerLogic.DbToGain(s.MasterDb),
            s.Monitor.On ? (float)MixerLogic.DbToGain(s.Monitor.GainDb) : 0f);
    }

    private void OnProgress(RecordingProgress p)
    {
        try
        {
            _player.SetRecording(new PlayerRecording(p.Active, p.Path, p.Seconds, p.Error));
            if (!p.Active) _player.HoldInput(false);
        }
        catch (ObjectDisposedException)
        {
            _log.LogDebug("the player was disposed before the recording ended");
        }
    }
}
