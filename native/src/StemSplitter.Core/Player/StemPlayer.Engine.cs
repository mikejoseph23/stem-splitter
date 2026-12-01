using Microsoft.Extensions.Logging;
using StemSplitter.Core.Mixer;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Player;

public sealed partial class StemPlayer
{
    // The audio engine is opened when a track is first played, with as many stems as the track has, on the device the
    // settings name, and kept open until the stem count or the device changes. File playback never opens an input device:
    // that would raise the microphone permission prompt. Monitoring (M18) opens it when it is asked for.

    private void EnsureEngineLocked()
    {
        var output = _audio.Output;
        if (!output.Supported) throw new PlayerRefusedException(output.Reason ?? "Audio playback is not available on this machine.");

        int stems = _sources.Length;
        string? device = _settings.OutputDevice;
        if (_engineOpen && _openStems == stems && _openDevice == device && _audio.Status != AudioEngineStatus.Lost) return;

        _engineOpen = false;
        try { _audio.Close(); }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException) { _log.LogDebug(ex, "close before reopening failed"); }

        try
        {
            try { _audio.Open(new AudioEngineConfig(device, null, stems)); }
            catch (Exception ex) when (device is not null && ex is InvalidOperationException or NotSupportedException)
            {
                // The saved device is gone (unplugged since last time): the system default is the best guess. The setting is left alone.
                _log.LogWarning(ex, "output device {Device} could not be opened; using the default", device);
                device = null;
                _audio.Open(new AudioEngineConfig(null, null, stems));
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException)
        {
            throw new PlayerRefusedException(ex.Message, ex);
        }

        _engineOpen = true;
        _openStems = stems;
        _openDevice = _settings.OutputDevice;
        _underrunsSeen = _audio.Clock.Underruns;
        ApplyGainsLocked();
    }

    /// <summary>Pushes the resolved stem gains and the master fader to the engine. Lock held.</summary>
    private void ApplyGainsLocked()
    {
        if (!_engineOpen) return;
        var gains = MixerLogic.ResolveGains(_stems);
        try
        {
            for (int i = 0; i < gains.Length && i < _openStems; i++) _audio.SetStemGain(i, (float)gains[i]);
            _audio.SetMasterGain((float)MixerLogic.DbToGain(_masterDb));
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            _log.LogWarning(ex, "could not set the gains");
        }
    }

    // --------------------------------------------------------------------------------- device changes

    private void OnEngineStatus(AudioEngineStatus status)
    {
        if (status != AudioEngineStatus.Lost) return;
        (PlayerSnapshot, long) published;
        lock (_gate)
        {
            if (_disposed) return;
            DeviceLostLocked(null);
            published = PublishLocked();
        }
        Raise(published);
    }

    /// <summary>
    /// The output device went away: pause where the playhead is, remember the sentence, and refuse to play until a device
    /// is chosen again. Lock held.
    /// </summary>
    private void DeviceLostLocked(string? reason)
    {
        _deviceError = reason ?? _audio.Output.Reason ?? FakeAudioEngine.LostReason;
        if (_wantPlay)
        {
            _pos = PositionLocked();
            _wantPlay = false;
            _rest = Rest.Paused;
        }
        _buffering = false;
        _live = null;
        _engineOpen = false;
        StopEngineLocked();
    }

    /// <inheritdoc />
    public void SetOutputDevice(string? deviceId)
    {
        (PlayerSnapshot, long) published;
        PlayerRefusedException? refused = null;
        lock (_gate)
        {
            ThrowIfDisposed();
            _settings.OutputDevice = deviceId;
            if (_wantPlay)
            {
                _pos = PositionLocked();
                StopRunLocked();
                _rest = Rest.Paused;
            }
            _deviceError = null;
            _engineOpen = false;
            try { _audio.Close(); }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException) { _log.LogDebug(ex, "close failed"); }
            if (_info is not null)
            {
                try { EnsureEngineLocked(); }
                catch (PlayerRefusedException ex)
                {
                    _deviceError = ex.Message;
                    refused = ex;
                }
            }
            published = PublishLocked();
        }
        Raise(published);
        if (refused is not null) throw new PlayerRefusedException(refused.Message, refused);
    }
}
