using Microsoft.Win32;
using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Windows;

/// <summary>What Windows' privacy switches for the microphone say, read from where Settings writes them.</summary>
/// <param name="Device">"Microphone access" for this device (machine-wide; an administrator's switch).</param>
/// <param name="User">"Microphone access" for this user.</param>
/// <param name="DesktopApps">"Let desktop apps access your microphone" (the switch that covers Stem Splitter).</param>
public sealed record MicrophonePrivacy(bool? Device, bool? User, bool? DesktopApps)
{
    /// <summary>Microphone access as a capability: off means one of the three switches is off, and the sentence says which.</summary>
    public Capability Access => (Device, User, DesktopApps) switch
    {
        (false, _, _) => Capability.No(
            "Microphone access is turned off for this device in Windows Settings (Privacy & security, Microphone); an administrator of this computer has to turn it on."),
        (_, false, _) => Capability.No(
            "Microphone access is turned off in Windows Settings (Privacy & security, Microphone). Turn on Microphone access, then try again."),
        (_, _, false) => Capability.No(
            "Windows does not let desktop apps use the microphone. Turn on Let desktop apps access your microphone in Windows Settings (Privacy & security, Microphone), then try again."),
        _ => Capability.Yes,
    };
}

/// <summary>
/// Permissions on Windows. Capturing other apps' audio needs none (WASAPI loopback asks nobody). The microphone has
/// privacy switches in Settings but no prompt for a desktop app: when a switch is off, the input device opens and delivers
/// silence. So the state is read from the registry (the values Settings writes under <c>CapabilityAccessManager</c>), never
/// asked for, and a request only reads it again.
/// </summary>
public sealed class WindowsPermissions : IPermissions
{
    private const string ConsentStore = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";

    private readonly Func<MicrophonePrivacy> _read;

    /// <summary>Reads the real switches.</summary>
    public WindowsPermissions() : this(ReadRegistry) { }

    /// <summary>Reads the switches through <paramref name="read"/> (tests).</summary>
    public WindowsPermissions(Func<MicrophonePrivacy> read) => _read = read;

    /// <summary>The microphone privacy switches, as a capability with the sentence to show when one is off.</summary>
    public Capability MicrophoneAccess => _read().Access;

    /// <inheritdoc />
    public Capability Supports(PermissionKind kind) => OperatingSystem.IsWindows()
        ? Capability.Yes
        : Capability.No("Windows privacy settings are only read on Windows.");

    /// <inheritdoc />
    public Task<PermissionState> CheckAsync(PermissionKind kind) => Task.FromResult(kind switch
    {
        PermissionKind.SystemAudio => PermissionState.Granted,
        _ => MicrophoneAccess.Supported ? PermissionState.Granted : PermissionState.Denied,
    });

    /// <inheritdoc />
    /// <remarks>Windows shows no prompt to a desktop app, so this reads the switches again.</remarks>
    public Task<PermissionState> RequestAsync(PermissionKind kind) => CheckAsync(kind);

    /// <summary>Reads the three switches; a value that is missing counts as on (the Windows default).</summary>
    public static MicrophonePrivacy ReadRegistry()
    {
        if (!OperatingSystem.IsWindows()) return new MicrophonePrivacy(null, null, null);
        return new MicrophonePrivacy(
            Allowed(Registry.LocalMachine, ConsentStore),
            Allowed(Registry.CurrentUser, ConsentStore),
            Allowed(Registry.CurrentUser, ConsentStore + @"\NonPackaged"));
    }

    /// <summary>"Allow" is true, "Deny" is false, anything else (missing, unreadable) is null.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool? Allowed(RegistryKey hive, string subKey)
    {
        try
        {
            using var key = hive.OpenSubKey(subKey);
            return (key?.GetValue("Value") as string) switch
            {
                "Allow" => true,
                "Deny" => false,
                _ => null,
            };
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}
