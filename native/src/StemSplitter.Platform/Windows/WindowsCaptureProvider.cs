using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Live;
using StemSplitter.Core.Platform;
using StemSplitter.Platform.Capture;
using StemSplitter.Platform.Windows.Capture;

namespace StemSplitter.Platform.Windows;

/// <summary>
/// Capture on Windows.
/// <para><b>Apps</b> and <b>the whole system</b> come from WASAPI process loopback (Windows 10 version 2004 or later)
/// through <c>stemcapturewin.dll</c>: an app is the tree of its top process, the system is everything except this app's
/// own tree (so the separated stems never feed back). No permission is asked.</para>
/// <para><b>Input devices</b> come from <see cref="IAudioEngine"/>, as on macOS. Windows' microphone privacy switches give
/// silence rather than an error, so <see cref="CheckPermissionAsync"/> reads them first.</para>
/// <para>Windows cannot mute an app for everyone but the capture. With <see cref="CaptureOptions.MuteSource"/> an app is
/// turned down to -60 dB and the capture turned up to match (<see cref="SessionDucker"/>); its level goes back when the
/// capture stops, and after a crash, on the next start (<see cref="ReapLeftovers"/>).</para>
/// </summary>
public sealed class WindowsCaptureProvider : ICaptureProvider, ICaptureCleanup, ICaptureMuting
{
    /// <summary>The system target's id.</summary>
    public const string SystemId = "system";

    /// <summary>The file in the data folder that remembers the volumes owed to apps that were turned down.</summary>
    public const string LedgerFileName = "capture-volumes.json";

    private readonly IAudioEngine _audio;
    private readonly IPermissions _permissions;
    private readonly IWindowsCaptureNative _native;
    private readonly WinStreamOptions _streamOptions;
    private readonly string _ledgerPath;
    private readonly ILoggerFactory _loggers;
    private readonly ILogger _log;
    private int _ducking; // streams that may have an app turned down right now

    /// <summary>Builds the provider over the real capture library.</summary>
    public WindowsCaptureProvider(IAudioEngine audio, IPermissions permissions, IAppPaths paths, ILoggerFactory? loggers = null)
        : this(audio, permissions, new WindowsCaptureNative(), new WinStreamOptions(), Path.Combine(paths.DataRoot, LedgerFileName), loggers)
    {
    }

    internal WindowsCaptureProvider(IAudioEngine audio, IPermissions permissions, IWindowsCaptureNative native, WinStreamOptions streamOptions,
        string ledgerPath, ILoggerFactory? loggers = null)
    {
        _audio = audio;
        _permissions = permissions;
        _native = native;
        _streamOptions = streamOptions;
        _ledgerPath = ledgerPath;
        _loggers = loggers ?? NullLoggerFactory.Instance;
        _log = _loggers.CreateLogger<WindowsCaptureProvider>();
    }

    /// <inheritdoc />
    public Capability Supports(CaptureKind kind) => kind == CaptureKind.InputDevice
        ? _audio.Monitoring
        : _native.Availability;

    /// <inheritdoc />
    public Task<IReadOnlyList<CaptureTarget>> ListTargetsAsync() => Task.Run<IReadOnlyList<CaptureTarget>>(() =>
    {
        var targets = new List<CaptureTarget>();
        if (_native.Availability.Supported)
        {
            RestoreWhenIdle();
            try { targets.AddRange(WindowsAppGroups.Targets(WindowsAppGroups.Audible(_native, _streamOptions.OwnPid))); }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
            {
                _log.LogWarning(ex, "the audible apps could not be listed");
            }
            targets.Add(new CaptureTarget(CaptureKind.System, SystemId, "System"));
        }
        if (_audio.Monitoring.Supported)
        {
            try { targets.AddRange(_audio.Devices(DeviceKind.Input).Select(d => new CaptureTarget(CaptureKind.InputDevice, d.Id, d.Name))); }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or DllNotFoundException)
            {
                _log.LogWarning(ex, "the input devices could not be listed");
            }
        }
        return targets;
    });

    /// <inheritdoc />
    public Task<PermissionState> CheckPermissionAsync(CaptureKind kind) =>
        _permissions.CheckAsync(kind == CaptureKind.InputDevice ? PermissionKind.Microphone : PermissionKind.SystemAudio);

    /// <inheritdoc />
    /// <exception cref="NotSupportedException">This kind of capture does not work here.</exception>
    /// <exception cref="InvalidOperationException">Windows refused, or the app is not playing audio.</exception>
    public ICaptureStream Open(CaptureTarget target, CaptureOptions options)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(options);
        var support = Supports(target.Kind);
        if (!support.Supported) throw new NotSupportedException(support.Reason);
        if (target.Kind == CaptureKind.InputDevice)
            return new EngineInputCaptureStream(_audio, target.DisplayName, log: _loggers.CreateLogger<EngineInputCaptureStream>());
        RestoreWhenIdle();
        if (!options.MuteSource || target.Kind != CaptureKind.App)
            return new WindowsLoopbackStream(_native, target, options, _streamOptions, log: _loggers.CreateLogger<WindowsLoopbackStream>());

        var ducker = new SessionDucker(_native, _ledgerPath, _loggers.CreateLogger<SessionDucker>());
        Interlocked.Increment(ref _ducking);
        try
        {
            return new WindowsLoopbackStream(_native, target, options, _streamOptions, ducker, log: _loggers.CreateLogger<WindowsLoopbackStream>(),
                onDisposed: () => Interlocked.Decrement(ref _ducking));
        }
        catch
        {
            Interlocked.Decrement(ref _ducking);
            throw;
        }
    }

    /// <summary>
    /// An app that quit while it was turned down cannot be turned back up (its session went with it), and Windows starts its
    /// next run at the remembered level. So whenever no capture is turning anything down, the levels still owed are put
    /// back on any of those apps playing now.
    /// </summary>
    private void RestoreWhenIdle()
    {
        if (Volatile.Read(ref _ducking) == 0) ReapLeftovers();
    }

    /// <summary>Only an app is turned down; the whole system and an input device keep playing as they were.</summary>
    public bool SilencesSource(CaptureKind kind) => kind == CaptureKind.App;

    /// <summary>Puts back the volume of apps an earlier run turned down and never restored (it crashed or was killed).</summary>
    public int ReapLeftovers()
    {
        if (!_native.Availability.Supported) return 0;
        try
        {
            int restored = SessionDucker.RestoreLeftovers(_native, _ledgerPath, _log);
            if (restored > 0) _log.LogInformation("put back the volume of {Count} app sessions an earlier run left turned down", restored);
            return restored;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or DllNotFoundException or EntryPointNotFoundException)
        {
            return 0;
        }
    }
}
