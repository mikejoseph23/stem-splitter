using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Player;

/// <summary>A change to input monitoring; a member left null stays as it is.</summary>
/// <param name="Device">An input device, by id or by the name the device list shows; "default" or an empty value means the system default.</param>
/// <param name="On">Monitoring on or off.</param>
/// <param name="GainDb">The monitor's fader in dB (+6 to -60; -60 is silence).</param>
public sealed record MonitorChange(string? Device = null, bool? On = null, double? GainDb = null);

/// <summary>Input monitoring as the commands see it: the state, and a way to change it that checks the microphone permission first.</summary>
public interface IMonitorControl
{
    /// <summary>The monitor part of the player state.</summary>
    PlayerMonitor Current { get; }

    /// <summary>What the OS says about the microphone permission, without asking: granted, denied, notDetermined, unknown or unsupported.</summary>
    Task<string> MicrophoneStateAsync();

    /// <summary>
    /// Applies a change. Turning monitoring on (or changing the device while it is on) first checks the microphone
    /// permission and asks for it when it was never asked; the input device is not opened without it.
    /// </summary>
    /// <exception cref="PlayerRefusedException">The permission is missing, the device is unknown or cannot be opened, or a recording is running.</exception>
    Task<PlayerMonitor> SetAsync(MonitorChange change, CancellationToken ct = default);
}

/// <summary>
/// Input monitoring over the file player: the input device goes straight to the output inside the audio engine, never
/// through the model or the live delay, so it works the same in file mode and in live mode. This class is the permission
/// gate in front of <see cref="StemPlayer"/>'s monitor state.
/// </summary>
public sealed class InputMonitor : IMonitorControl
{
    /// <summary>The sentence when the OS has the microphone switched off for the app.</summary>
    public const string DeniedSentence =
        "Microphone access is turned off for Stem Splitter. Allow it in the system's privacy settings (on a Mac: System Settings, Privacy & Security, Microphone), then try again.";

    private readonly StemPlayer _player;
    private readonly IPermissions _permissions;
    private readonly ILogger _log;

    /// <summary>Builds the monitor over <paramref name="player"/>.</summary>
    public InputMonitor(StemPlayer player, IPermissions permissions, ILogger<InputMonitor>? logger = null)
    {
        _player = player;
        _permissions = permissions;
        _log = logger ?? NullLogger<InputMonitor>.Instance;
    }

    /// <inheritdoc />
    public PlayerMonitor Current => _player.Current.Monitor;

    /// <inheritdoc />
    public async Task<string> MicrophoneStateAsync()
    {
        if (!_permissions.Supports(PermissionKind.Microphone).Supported) return Name(PermissionState.Unsupported);
        return Name(await _permissions.CheckAsync(PermissionKind.Microphone).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public async Task<PlayerMonitor> SetAsync(MonitorChange change, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        bool opensInput = change.On == true || (change.On is null && _player.Current.Monitor.On && change.Device is not null);
        if (opensInput) await RequireMicrophoneAsync().ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return _player.ApplyMonitor(change);
    }

    /// <summary>Granted, or the sentence saying why not. A seam that cannot report (this OS has no prompt) lets the device open.</summary>
    private async Task RequireMicrophoneAsync()
    {
        if (!_permissions.Supports(PermissionKind.Microphone).Supported) return;
        var state = await _permissions.CheckAsync(PermissionKind.Microphone).ConfigureAwait(false);
        if (state == PermissionState.NotDetermined)
        {
            // Only the app bundle may show the prompt (the OS attributes it to the process that asks); a terminal host
            // reaches this only when a person chose to turn monitoring on there.
            _log.LogInformation("asking for the microphone permission");
            state = await _permissions.RequestAsync(PermissionKind.Microphone).ConfigureAwait(false);
        }
        if (state == PermissionState.Denied || state == PermissionState.NotDetermined) throw new PlayerRefusedException(DeniedSentence);
    }

    internal static string Name(PermissionState state) => state switch
    {
        PermissionState.Granted => "granted",
        PermissionState.Denied => "denied",
        PermissionState.NotDetermined => "notDetermined",
        PermissionState.Unsupported => "unsupported",
        _ => "unknown",
    };
}
