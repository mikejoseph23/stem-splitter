using Microsoft.Extensions.Logging;
using StemSplitter.Core.Mixer;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Localization;

namespace StemSplitter.Core.Player;

public sealed partial class StemPlayer
{
    // The audio engine is opened when a track is first played, with as many stems as the track has, on the device the
    // settings name, and kept open until the stem count or the device changes. File playback never opens an input device:
    // that would raise the microphone permission prompt. Monitoring (M18) opens it when it is asked for.

    private void EnsureEngineLocked()
    {
        var output = _audio.Output;
        if (!output.Supported) throw new PlayerRefusedException(output.Reason ?? CoreText.Get("Player.PlaybackUnavailable"));

        int stems = EngineStems;
        int? click = ClickStem; // the count-in's channel stays out of the time stretch
        string? device = _settings.OutputDevice;
        string? input = InputWantedLocked();
        if (_engineOpen && _openStems == stems && _openClick == click && _openDevice == device && _openInput == input && _audio.Status != AudioEngineStatus.Lost) return;

        _engineOpen = false;
        try { _audio.Close(); }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException) { _log.LogDebug(ex, "close before reopening failed"); }

        try
        {
            try { _audio.Open(new AudioEngineConfig(device, input, stems, UnstretchedStem: click)); }
            catch (Exception ex) when (input is not null && ex is InvalidOperationException or NotSupportedException)
            {
                // The input device cannot be opened (taken away, or the OS refused it): play without it, monitoring off.
                _log.LogWarning(ex, "input device {Input} could not be opened; monitoring is off", input);
                _inputProblem = CoreText.Format("Monitor.InputOpenFailed", ex.Message);
                _monitor = _monitor with { On = false };
                input = null;
                _audio.Open(new AudioEngineConfig(device, null, stems, UnstretchedStem: click));
            }
        }
        catch (Exception ex) when (device is not null && ex is InvalidOperationException or NotSupportedException)
        {
            // The saved device is gone (unplugged since last time): the system default is the best guess. The setting is left alone.
            _log.LogWarning(ex, "output device {Device} could not be opened; using the default", device);
            device = null;
            try { _audio.Open(new AudioEngineConfig(null, input, stems, UnstretchedStem: click)); }
            catch (Exception inner) when (inner is InvalidOperationException or NotSupportedException or ArgumentException)
            {
                throw new PlayerRefusedException(inner.Message, inner);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException)
        {
            throw new PlayerRefusedException(ex.Message, ex);
        }

        _engineOpen = true;
        _openStems = stems;
        _openClick = click;
        _openDevice = _settings.OutputDevice;
        _openInput = input;
        _underrunsSeen = _audio.Clock.Underruns;
        ApplyGainsLocked();
        ApplyMonitorToEngineLocked();
        ApplySpeedLocked();
        ApplyTransposeLocked();
    }

    /// <summary>Pushes the speed to the engine. Lock held.</summary>
    private void ApplySpeedLocked()
    {
        if (!_engineOpen) return;
        try { _audio.SetSpeed(_speed); }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException)
        {
            _log.LogWarning(ex, "could not set the speed to {Speed}", _speed);
        }
    }

    /// <inheritdoc />
    public void SetSpeed(double speed)
    {
        (PlayerSnapshot, long) published;
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_liveFeed is not null || _liveInfo is not null) throw new PlayerRefusedException(CoreText.Get("Player.SpeedNotLive"));
            if (!PlaybackSpeed.IsAllowed(speed))
                throw new PlayerRefusedException(CoreText.Format("Player.SpeedRange",
                    PlaybackSpeed.ToPercent(PlaybackSpeed.Min), PlaybackSpeed.ToPercent(PlaybackSpeed.Max), PlaybackSpeed.ToPercent(PlaybackSpeed.Step)));
            speed = PlaybackSpeed.Snap(speed);
            if (speed != PlaybackSpeed.Normal && _audio.TimeStretch is { Supported: false } stretch)
                throw new PlayerRefusedException(stretch.Reason ?? CoreText.Get("Player.SpeedUnavailable"));
            bool stopped = StopTrainerLocked(); // a speed set by hand takes over from the trainer
            if (!ChangeSpeedLocked(speed) && !stopped) return;
            published = PublishLocked();
        }
        Raise(published);
    }

    /// <summary>Pushes the transpose to the engine. Lock held.</summary>
    private void ApplyTransposeLocked()
    {
        if (!_engineOpen) return;
        try { _audio.SetTranspose(_transpose); }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException)
        {
            _log.LogWarning(ex, "could not set the transpose to {Transpose}", _transpose);
        }
    }

    /// <inheritdoc />
    public void SetTranspose(int semitones)
    {
        (PlayerSnapshot, long) published;
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_liveFeed is not null || _liveInfo is not null) throw new PlayerRefusedException(CoreText.Get("Player.TransposeNotLive"));
            if (!PlaybackTranspose.IsAllowed(semitones))
                throw new PlayerRefusedException(CoreText.Format("Player.TransposeRange", PlaybackTranspose.Format(PlaybackTranspose.Min), PlaybackTranspose.Format(PlaybackTranspose.Max)));
            if (semitones != PlaybackTranspose.None && _audio.TimeStretch is { Supported: false } stretch)
                throw new PlayerRefusedException(stretch.Reason ?? CoreText.Get("Player.TransposeUnavailable"));
            if (semitones == _transpose) return;
            // The clicks ride the channel the stretcher leaves out and the speed is unchanged, so a count-in in progress
            // keeps its queued clicks.
            _transpose = semitones;
            ApplyTransposeLocked();
            published = PublishLocked();
        }
        Raise(published);
    }

    /// <summary>Pushes the resolved stem gains and the master fader to the engine. Lock held.</summary>
    private void ApplyGainsLocked()
    {
        if (!_engineOpen) return;
        var gains = MixerLogic.ResolveGains(_stems, _soloOthersDb);
        try
        {
            for (int i = 0; i < gains.Length && i < _openStems; i++) _audio.SetStemGain(i, (float)gains[i]);
            if (_liveFeed is null && _sources.Length < _openStems) _audio.SetStemGain(_sources.Length, ClickGain);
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
        CatchUpTrainerLocked();
        _deviceError = reason ?? _audio.Output.Reason ?? FakeAudioEngine.LostReason;
        if (_wantPlay)
        {
            _pos = PositionLocked();
            _wantPlay = false;
            _rest = Rest.Paused;
        }
        _buffering = false;
        _priming = false;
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
