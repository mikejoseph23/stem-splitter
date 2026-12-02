using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using StemSplitter.Core.Mixer;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Player;

public sealed partial class StemPlayer
{
    // Input monitoring: the input device goes straight to the output inside the audio engine (the shim mixes it with the
    // stems in the device callback), so it never passes through the model or the live delay and works in file mode and in
    // live mode alike. What lives here is the player's side of it:
    //
    //  * the state in the snapshot (device name, on, gain), with the device and the gain remembered in settings.json and
    //    monitoring itself always off at launch (the microphone is never opened until someone asks);
    //  * the engine is opened with the input device only while monitoring is on (or a recording that began with it on is
    //    still running), so the microphone indicator is lit only when it should be. Changing that means reopening the
    //    engine, which resumes whatever was playing where it was;
    //  * monitoring with no track open opens the engine with one silent stem and keeps the device running, so you hear
    //    yourself without loading anything.
    //
    // The microphone permission is checked before any of this, in InputMonitor.

    /// <summary>The settings key for the monitor's fader.</summary>
    public const string MonitorGainKey = "monitor.gainDb";

    private string? _openInput;         // the input device the engine was opened with, or null for none
    private bool _holdInput;            // a recording that began with monitoring on, or a capture from an input device, keeps the input open
    private string? _holdInputDevice;   // the device a capture from an input device holds open; null holds the saved one
    private string? _inputProblem;      // why the last implicit open dropped the input, for the monitor command to report

    /// <summary>Reads the saved device and fader into the snapshot. Called once from the constructor.</summary>
    private void InitMonitor()
    {
        double gain = MixerLogic.ClampDb(_settings.GetNode(MonitorGainKey));
        string? stored = _settings.InputDevice;
        string? name = null;
        if (stored is not null)
        {
            try { name = FindInput(stored)?.Name; }
            catch (Exception ex) when (IsAudioFailure(ex)) { _log.LogDebug(ex, "input devices could not be listed"); }
        }
        _monitor = new PlayerMonitor(name, false, gain);
    }

    /// <summary>
    /// Changes the monitor (the device, on or off, the fader) and reopens the audio engine when it must. Called by
    /// <see cref="InputMonitor"/> after the permission check.
    /// </summary>
    /// <exception cref="PlayerRefusedException">The device is unknown or cannot be opened, monitoring is not available here, or a recording would be cut.</exception>
    internal PlayerMonitor ApplyMonitor(MonitorChange change)
    {
        (PlayerSnapshot, long) published;
        PlayerMonitor result;
        PlayerRefusedException? refused = null;
        lock (_gate)
        {
            ThrowIfDisposed();
            var before = _monitor;
            string? storedBefore = _settings.InputDevice;
            try { ApplyMonitorLocked(change); }
            catch (PlayerRefusedException ex)
            {
                // Nothing half-applied: back to what was there, input closed if it cannot be had.
                _monitor = before with { On = before.On && _openInput is not null };
                if (_settings.InputDevice != storedBefore) _settings.InputDevice = storedBefore;
                refused = ex;
            }
            published = PublishLocked();
            result = _monitor;
        }
        Raise(published);
        Wake();
        if (refused is not null) throw new PlayerRefusedException(refused.Message, refused);
        return result;
    }

    private void ApplyMonitorLocked(MonitorChange change)
    {
        if (!_engineOpen) _openInput = null;   // a lost or closed device holds no input
        bool on = change.On ?? _monitor.On;
        if (on && !_audio.Monitoring.Supported)
            throw new PlayerRefusedException(_audio.Monitoring.Reason ?? "Input monitoring is not available on this machine.");

        string? stored = _settings.InputDevice;
        string? name = _monitor.Device;
        if (change.Device is not null)
        {
            if (change.Device.Length == 0 || string.Equals(change.Device, "default", StringComparison.OrdinalIgnoreCase))
            {
                stored = null;
                name = null;
            }
            else
            {
                var chosen = FindInput(change.Device)
                    ?? throw new PlayerRefusedException($"There is no input device called \"{change.Device}\". List them with `stem-splitter devices list --kind input`.");
                stored = chosen.Id;
                name = chosen.Name;
            }
        }
        double gain = change.GainDb is { } g ? MixerLogic.ClampDb(g) : _monitor.GainDb;

        // Does the engine have to be reopened? Only when the input it is open with is not the one wanted now.
        var device = on || _holdInput ? ResolveInputLocked(stored) : null;
        string? wanted = device?.Id;
        if (on && device is not null) name = device.Name;   // the default device shows by its name once it is in use
        bool reopen = _engineOpen ? _openInput != wanted : false;
        if (reopen && _recording.Active && wanted is not null)
            throw new PlayerRefusedException("Stop the recording before you change the input device or turn monitoring on, because the audio has to be reopened. Turn monitoring on first, then record.");

        if (stored != _settings.InputDevice) _settings.InputDevice = stored;
        if (change.GainDb is not null) _settings.SetNode(MonitorGainKey, JsonValue.Create(gain));
        _monitor = new PlayerMonitor(name, on, gain);
        _inputProblem = null;

        if (reopen || (!_engineOpen && on)) ReopenEngineLocked();
        else if (_engineOpen) ApplyMonitorToEngineLocked();

        if (on && _openInput is null)
            throw new PlayerRefusedException(_inputProblem ?? "The input device could not be opened.");
        if (on && _engineOpen) StartEngineLocked();
        else if (!on && _engineOpen && !_wantPlay) StopEngineLocked();
    }

    /// <summary>
    /// Keeps the input device open for a running recording that began with monitoring on, even if monitoring is turned
    /// off meanwhile (closing it would cut a hole in the recording). Releasing it closes the input again.
    /// </summary>
    /// <param name="hold">True to keep it open, false to release it.</param>
    /// <param name="deviceId">The device to hold, by id; null holds the one saved in the settings. A capture from an input device holds the device it captures.</param>
    public void HoldInput(bool hold, string? deviceId = null)
    {
        (PlayerSnapshot, long)? published = null;
        lock (_gate)
        {
            if (_disposed) return;
            string? device = hold ? deviceId : null;
            if (_holdInput == hold && _holdInputDevice == device) return;
            _holdInput = hold;
            _holdInputDevice = device;
            if (!hold && !_monitor.On && _openInput is not null)
            {
                try { ReopenEngineLocked(); }
                catch (PlayerRefusedException ex) { _log.LogWarning(ex, "the input could not be released"); }
                published = PublishLocked();
            }
        }
        if (published is { } p) Raise(p);
    }

    /// <summary>
    /// Closes and reopens the engine so its input matches what is wanted now, and puts back what was playing, at the
    /// place it was. With monitoring on and nothing playing it leaves the device running. Lock held.
    /// </summary>
    private void ReopenEngineLocked()
    {
        bool wasPlaying = _wantPlay;
        long pos = Math.Max(0, PositionLocked());
        if (wasPlaying)
        {
            _pos = pos;
            StopRunLocked();
            _rest = Rest.Paused;
        }
        _engineOpen = false;
        try { _audio.Close(); }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException) { _log.LogDebug(ex, "close before reopening failed"); }

        if (wasPlaying)
        {
            EnsureEngineLocked();
            _wantPlay = true;
            _rest = Rest.Paused;
            try
            {
                if (_liveFeed is { } feed) BeginLiveRunLocked(_liveAtEdge ? feed.LiveEdge : Math.Max(pos, feed.OldestAvailable));
                else BeginRunLocked();
            }
            catch (PlayerRefusedException)
            {
                _wantPlay = false;
                _live = null;
                throw;
            }
        }
        else if (_monitor.On)
        {
            EnsureEngineLocked();
            StartEngineLocked();
        }
        else
        {
            _openInput = null;
        }
    }

    /// <summary>The input the engine should be opened with right now (an id), or null for none. Never throws: an input that cannot be had turns monitoring off.</summary>
    private string? InputWantedLocked()
    {
        if (!_monitor.On && !_holdInput) return null;
        try { return ResolveInputLocked(!_monitor.On && _holdInputDevice is not null ? _holdInputDevice : _settings.InputDevice).Id; }
        catch (PlayerRefusedException ex)
        {
            _log.LogWarning(ex, "the input device is not available; monitoring is off");
            _inputProblem = ex.Message;
            _monitor = _monitor with { On = false };
            return null;
        }
    }

    /// <summary>The device for a saved choice (null is the system default).</summary>
    private AudioDevice ResolveInputLocked(string? stored)
    {
        AudioDevice? device;
        try { device = FindInput(stored); }
        catch (Exception ex) when (IsAudioFailure(ex)) { throw new PlayerRefusedException($"The input devices could not be listed: {ex.Message}", ex); }
        if (device is not null) return device;
        throw new PlayerRefusedException(stored is null
            ? "No input device was found. Connect a microphone or an instrument interface."
            : $"The input device \"{stored}\" is not connected. Choose another input device.");
    }

    /// <summary>An input device by id or, failing that, by name; null (or "default") is the system default.</summary>
    private AudioDevice? FindInput(string? choice)
    {
        if (!_audio.Monitoring.Supported) return null;
        var devices = _audio.Devices(DeviceKind.Input);
        if (string.IsNullOrWhiteSpace(choice) || string.Equals(choice, "default", StringComparison.OrdinalIgnoreCase))
            return devices.FirstOrDefault(d => d.IsDefault) ?? devices.FirstOrDefault();
        return devices.FirstOrDefault(d => d.Id == choice)
            ?? devices.FirstOrDefault(d => string.Equals(d.Name, choice, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Gives the open engine the monitor's on/off and fader. Lock held.</summary>
    private void ApplyMonitorToEngineLocked()
    {
        if (!_engineOpen) return;
        try { _audio.SetMonitor(_monitor.On && _openInput is not null, (float)MixerLogic.DbToGain(_monitor.GainDb)); }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            _log.LogWarning(ex, "could not set the monitor");
        }
    }

    /// <summary>True when stopping the device would silence monitoring that is on. Lock held.</summary>
    private bool MonitorKeepsDeviceRunningLocked() => _engineOpen && _openInput is not null && _monitor.On;

    private static bool IsAudioFailure(Exception ex) =>
        ex is InvalidOperationException or NotSupportedException or DllNotFoundException or EntryPointNotFoundException;
}
