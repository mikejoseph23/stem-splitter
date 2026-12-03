using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Linux;

/// <summary>
/// Permissions on Linux. A desktop app (an AppImage, or anything outside a Flatpak or Snap sandbox) records from input
/// devices and monitor sources through PulseAudio or PipeWire with no prompt and no per-app switch, so both kinds are
/// granted. A muted or missing input shows up as silence, which the capture stream reports in a sentence.
/// </summary>
public sealed class LinuxPermissions : IPermissions
{
    /// <inheritdoc />
    public Capability Supports(PermissionKind kind) => Capability.Yes;

    /// <inheritdoc />
    public Task<PermissionState> CheckAsync(PermissionKind kind) => Task.FromResult(PermissionState.Granted);

    /// <inheritdoc />
    /// <remarks>There is nothing to ask: this reads the state again.</remarks>
    public Task<PermissionState> RequestAsync(PermissionKind kind) => CheckAsync(kind);
}
