using StemSplitter.Core.Live;

namespace StemSplitter.Core.Platform;

/// <summary>
/// The demo mode's capture provider (screenshots and demos, <c>STEM_DEMO=1</c>): it lists the apps it is given as if
/// they were playing, reports every permission granted without asking, and capturing any of them streams one song in
/// real time on the injected clock, from the top and round again, as an app playing it would. The song is decoded the
/// first time a capture opens, not at startup.
/// </summary>
public sealed class DemoCaptureProvider : ICaptureProvider
{
    private readonly IReadOnlyList<CaptureTarget> _targets;
    private readonly Func<float[]> _loadSong;
    private readonly IClock _clock;
    private readonly object _gate = new();
    private float[]? _song;

    /// <summary>
    /// Lists <paramref name="targets"/>; a capture plays what <paramref name="loadSong"/> returns (interleaved stereo at
    /// 44.1 kHz, loaded once) at the pace of <paramref name="clock"/>.
    /// </summary>
    public DemoCaptureProvider(IReadOnlyList<CaptureTarget> targets, Func<float[]> loadSong, IClock clock)
    {
        _targets = targets;
        _loadSong = loadSong;
        _clock = clock;
    }

    /// <summary>The format every stream delivers.</summary>
    public static AudioFormat Format { get; } = new(44100, 2);

    /// <inheritdoc />
    public Capability Supports(CaptureKind kind) => Capability.Yes;

    /// <inheritdoc />
    public Task<IReadOnlyList<CaptureTarget>> ListTargetsAsync() => Task.FromResult(_targets);

    /// <inheritdoc />
    public Task<PermissionState> CheckPermissionAsync(CaptureKind kind) => Task.FromResult(PermissionState.Granted);

    /// <inheritdoc />
    public ICaptureStream Open(CaptureTarget target, CaptureOptions options) =>
        new SyntheticCaptureSource(Song(), Format, _clock, new SyntheticCaptureOptions { AtEnd = SyntheticEnd.Loop });

    private float[] Song()
    {
        lock (_gate) return _song ??= _loadSong(); // a failed load is not kept, so the next capture tries again
    }
}

/// <summary>Permissions that are always granted and never prompt: the demo mode, so no OS dialog appears in a screenshot.</summary>
public sealed class GrantedPermissions : IPermissions
{
    /// <inheritdoc />
    public Capability Supports(PermissionKind kind) => Capability.Yes;

    /// <inheritdoc />
    public Task<PermissionState> CheckAsync(PermissionKind kind) => Task.FromResult(PermissionState.Granted);

    /// <inheritdoc />
    public Task<PermissionState> RequestAsync(PermissionKind kind) => Task.FromResult(PermissionState.Granted);
}
