using StemSplitter.Core.Library;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Live;

/// <summary>What <c>capture.start</c> was asked to capture. Exactly one of <see cref="SimulatePath"/> or <see cref="Kind"/> is set.</summary>
/// <param name="Kind">App, System or an input device; null for a simulated capture.</param>
/// <param name="Id">The target's id from <c>capture.sources</c>, or null.</param>
/// <param name="Name">The target's display name as a person types it (<c>--app Music</c>), or null.</param>
/// <param name="SimulatePath">An audio file to play into the session as if it were captured, or null.</param>
/// <param name="KeepStems">Overrides the <c>live.keepStems</c> setting for this session; null follows the setting.</param>
public sealed record CaptureRequest(CaptureKind? Kind, string? Id = null, string? Name = null, string? SimulatePath = null, bool? KeepStems = null);

/// <summary>What can be captured here and what the OS has said about the permissions.</summary>
/// <param name="Targets">Audible apps, "System" and input devices, as the provider lists them (a provider that cannot capture may still list devices).</param>
/// <param name="App">Whether capturing one app works.</param>
/// <param name="System">Whether capturing the whole system works.</param>
/// <param name="Input">Whether capturing an input device works.</param>
/// <param name="SystemAudioPermission">The permission for capturing other apps' audio.</param>
/// <param name="MicrophonePermission">The permission for input devices.</param>
/// <param name="TierRefusal">When the machine's tier refuses live capture, its sentence; otherwise null.</param>
public sealed record CaptureSourcesInfo(
    IReadOnlyList<CaptureTarget> Targets,
    Capability App,
    Capability System,
    Capability Input,
    PermissionState SystemAudioPermission,
    PermissionState MicrophonePermission,
    string? TierRefusal);

/// <summary>A live session that has started.</summary>
/// <param name="Source">What is captured, by its display name.</param>
/// <param name="Kind"><c>app</c>, <c>system</c>, <c>input</c> or <c>simulate</c>.</param>
/// <param name="DelaySeconds">The session's fixed delay D.</param>
/// <param name="KeepingStems">True when the session's stems are being written to the library.</param>
/// <param name="SourceMuted">True when the original sound is silenced while it is captured.</param>
public sealed record CaptureStarted(string Source, string Kind, double DelaySeconds, bool KeepingStems, bool SourceMuted);

/// <summary>A live session that has stopped.</summary>
/// <param name="Source">What was captured.</param>
/// <param name="SecondsCaptured">How much was captured.</param>
/// <param name="LateWindows">Model windows that were not separated in time.</param>
/// <param name="Kept">The library track the session became, or null when its stems were not kept.</param>
/// <param name="RestoredTrack">The id of the file track that was open before the capture and is open again, or null.</param>
public sealed record CaptureStopped(string Source, double SecondsCaptured, long LateWindows, TrackInfo? Kept, string? RestoredTrack);

/// <summary>
/// Live capture as the commands see it: list what can be captured, start a session (which puts the player in live
/// mode and keeps separation of files off the model), stop it (which returns to the file track that was open).
/// </summary>
public interface ICaptureControl
{
    /// <summary>True while a session runs.</summary>
    bool IsLive { get; }

    /// <summary>Reads what can be captured and the permission states, without prompting.</summary>
    Task<CaptureSourcesInfo> SourcesAsync(CancellationToken ct = default);

    /// <summary>Starts a session and puts the player in live mode.</summary>
    /// <exception cref="Player.PlayerRefusedException">A capture is already running, the tier refuses live capture, the source is not supported here or not found, the permission is off, or the audio device cannot play.</exception>
    Task<CaptureStarted> StartAsync(CaptureRequest request, CancellationToken ct = default);

    /// <summary>Stops the session, keeps it when it keeps its stems, and returns the player to the file track that was open before.</summary>
    /// <exception cref="Player.PlayerRefusedException">No capture is running.</exception>
    Task<CaptureStopped> StopAsync(CancellationToken ct = default);
}
