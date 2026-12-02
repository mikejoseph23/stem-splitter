using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Mac;

// Replaced by M17 part B (libstemcapture, Core Audio process taps). Own file so M9 and M17 never collide.

/// <summary>
/// The macOS capture provider until the capture shim is built: it lists the input devices the audio engine knows (so the
/// source picker has something to show), says in one sentence that apps, the system and input capture are not built yet,
/// and opens nothing. It never touches a tap, an aggregate device or an input device, so it cannot raise a permission prompt.
/// </summary>
public sealed class MacCaptureProvider : ICaptureProvider
{
    /// <summary>What every kind of capture answers until the shim exists.</summary>
    public const string NotBuiltReason = "Capturing app or system audio is not built yet.";

    private readonly IAudioEngine _audio;

    /// <summary>Builds the placeholder over the audio engine (for the input device list).</summary>
    public MacCaptureProvider(IAudioEngine audio) => _audio = audio;

    /// <inheritdoc />
    public Capability Supports(CaptureKind kind) => Capability.No(kind == CaptureKind.InputDevice
        ? "Capturing from an input device is not built yet."
        : NotBuiltReason);

    /// <inheritdoc />
    public Task<IReadOnlyList<CaptureTarget>> ListTargetsAsync()
    {
        // Devices() reads names only; it does not open a device.
        var inputs = _audio.Monitoring.Supported
            ? _audio.Devices(DeviceKind.Input).Select(d => new CaptureTarget(CaptureKind.InputDevice, d.Id, d.Name)).ToList()
            : [];
        return Task.FromResult<IReadOnlyList<CaptureTarget>>(inputs);
    }

    /// <inheritdoc />
    public Task<PermissionState> CheckPermissionAsync(CaptureKind kind) => Task.FromResult(PermissionState.Unsupported);

    /// <inheritdoc />
    public ICaptureStream Open(CaptureTarget target, CaptureOptions options) =>
        throw new NotSupportedException(Supports(target.Kind).Reason);
}
