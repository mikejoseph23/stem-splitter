namespace StemSplitter.Core.Platform;

/// <summary>What the OS has said about a permission.</summary>
public enum PermissionState
{
    /// <summary>Not asked yet, or the OS cannot say.</summary>
    Unknown,

    /// <summary>The user has not been asked; asking shows the OS prompt.</summary>
    NotDetermined,

    /// <summary>Granted.</summary>
    Granted,

    /// <summary>Denied. The OS returns silence with no error, so callers must check before relying on it.</summary>
    Denied,

    /// <summary>This OS or build has no such permission or no way to ask.</summary>
    Unsupported,
}

/// <summary>The permissions the app can need.</summary>
public enum PermissionKind
{
    /// <summary>Microphone or other input devices.</summary>
    Microphone,

    /// <summary>Capturing another app's audio or the whole system's.</summary>
    SystemAudio,
}

/// <summary>Checks and requests OS permissions. Requesting must only ever happen from the app bundle, never a terminal.</summary>
public interface IPermissions
{
    /// <summary>Whether this seam can report on the permission at all.</summary>
    Capability Supports(PermissionKind kind);

    /// <summary>Reads the current state without prompting.</summary>
    Task<PermissionState> CheckAsync(PermissionKind kind);

    /// <summary>Shows the OS prompt if the state is <see cref="PermissionState.NotDetermined"/> and returns the new state.</summary>
    Task<PermissionState> RequestAsync(PermissionKind kind);
}
