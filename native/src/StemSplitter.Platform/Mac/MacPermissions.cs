using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Platform;
using StemSplitter.Platform.Mac.Capture;

namespace StemSplitter.Platform.Mac;

/// <summary>
/// The microphone and system-audio permissions on macOS.
/// </summary>
/// <remarks>
/// <para>The microphone has a public check and request (AVFoundation, through the capture shim).</para>
/// <para>System audio has neither: macOS shows its prompt the first time a tap's IO is started, and the only state check is
/// a private, read-only lookup that is cached per process (a process that has just been granted keeps reading "not
/// determined" until it restarts, so a grant this process saw is remembered here). <see cref="RequestAsync"/> therefore
/// starts a short throwaway tap on a worker thread, which is what raises the prompt, and decides from what the tap then
/// does: callbacks mean granted, a start that returns with no callbacks means refused, a start still blocked after the
/// timeout means the user has not answered.</para>
/// <para>macOS attributes a prompt to the process that asks, so a request only makes sense from the app bundle started
/// with <c>open</c>. Nothing here prompts unless <see cref="RequestAsync"/> is called.</para>
/// </remarks>
public sealed class MacPermissions : IPermissions
{
    /// <summary>How long a request waits for the user to answer a prompt.</summary>
    public static readonly TimeSpan PromptTimeout = TimeSpan.FromSeconds(120);

    private readonly IMacCaptureNative _native;
    private readonly TimeSpan _promptTimeout;
    private readonly TimeSpan _settle;
    private readonly ILogger _log;
    private volatile bool _systemAudioGranted;
    private readonly SemaphoreSlim _requestGate = new(1, 1);

    /// <summary>Builds the permissions over the real capture shim.</summary>
    public MacPermissions(ILogger<MacPermissions>? logger = null) : this(new MacCaptureNative(), PromptTimeout, TimeSpan.FromSeconds(3), logger) { }

    internal MacPermissions(IMacCaptureNative native, TimeSpan promptTimeout, TimeSpan settle, ILogger? logger = null)
    {
        _native = native;
        _promptTimeout = promptTimeout;
        _settle = settle;
        _log = logger ?? NullLogger.Instance;
    }

    /// <inheritdoc />
    public Capability Supports(PermissionKind kind) => _native.Availability;

    /// <inheritdoc />
    public Task<PermissionState> CheckAsync(PermissionKind kind)
    {
        if (!_native.Availability.Supported) return Task.FromResult(PermissionState.Unsupported);
        if (kind == PermissionKind.SystemAudio && _systemAudioGranted) return Task.FromResult(PermissionState.Granted);
        return Task.Run(() => kind == PermissionKind.Microphone ? _native.MicrophoneState() : _native.SystemAudioState());
    }

    /// <inheritdoc />
    public async Task<PermissionState> RequestAsync(PermissionKind kind)
    {
        if (!_native.Availability.Supported) return PermissionState.Unsupported;
        await _requestGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var state = await CheckAsync(kind).ConfigureAwait(false);
            if (state is not (PermissionState.NotDetermined or PermissionState.Unknown)) return state;
            return kind == PermissionKind.Microphone
                ? await Task.Run(() => _native.RequestMicrophone(_promptTimeout)).ConfigureAwait(false)
                : await Task.Run(RequestSystemAudio).ConfigureAwait(false);
        }
        finally
        {
            _requestGate.Release();
        }
    }

    private PermissionState RequestSystemAudio()
    {
        IMacTap tap;
        try
        {
            uint self = _native.SelfProcess();
            tap = _native.CreateTap(global: true, self == 0 ? [] : [self], mute: false); // unmuted: nothing is silenced by asking
        }
        catch (InvalidOperationException ex)
        {
            _log.LogWarning(ex, "the permission probe could not create a tap");
            return PermissionState.Unknown;
        }

        using (tap)
        {
            var started = Task.Run(() =>
            {
                try { tap.Start(); return true; }
                catch (InvalidOperationException ex) { _log.LogWarning(ex, "the permission probe could not start"); return false; }
            });
            var clock = System.Diagnostics.Stopwatch.StartNew();
            TimeSpan? returnedAt = null;
            while (clock.Elapsed < _promptTimeout)
            {
                if (tap.Stats().Callbacks > 0)
                {
                    _systemAudioGranted = true;
                    return PermissionState.Granted;
                }
                if (returnedAt is null && started.IsCompleted)
                {
                    if (!started.Result) return PermissionState.Unknown;
                    returnedAt = clock.Elapsed;
                }
                // The call came back and still nothing has been delivered: the user said no.
                if (returnedAt is { } at && clock.Elapsed - at >= _settle) return PermissionState.Denied;
                Thread.Sleep(50);
            }
            return PermissionState.NotDetermined; // the prompt is still up; the tap is destroyed, which lets the blocked call return
        }
    }
}
