using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Live;
using StemSplitter.Core.Platform;
using StemSplitter.Platform.Capture;
using StemSplitter.Platform.Mac.Capture;

namespace StemSplitter.Platform.Mac;

/// <summary>
/// The macOS capture provider: one app, the whole system, or an input device.
/// </summary>
/// <remarks>
/// <para><b>Apps and the system</b> use Core Audio process taps (macOS 14.2 and later) through <c>libstemcapture</c>. The
/// original is silenced while the capture runs (muted when tapped, on a private tap) and is back the moment the stream
/// stops or this process dies, so no exit path leaves the Mac quiet. An app is every process the shim attributes to it,
/// helpers included, owned by the current user; the whole system always excludes this app's own process. Apps that are
/// open but not playing are listed too (marked idle): capturing one waits for it to play and then follows it.</para>
/// <para><b>Input devices</b> come from <see cref="IAudioEngine"/>, which opens them when the player goes live.</para>
/// <para>Listing never prompts and opens nothing. Permission state comes from <see cref="IPermissions"/>. The prompts belong
/// to the process that asks, so a real capture only works from the app bundle started with <c>open</c>.</para>
/// </remarks>
public sealed class MacCaptureProvider : ICaptureProvider, ICaptureCleanup
{
    /// <summary>The system target's id.</summary>
    public const string SystemId = "system";

    private readonly IAudioEngine _audio;
    private readonly IPermissions _permissions;
    private readonly IMacCaptureNative _native;
    private readonly MacStreamOptions _streamOptions;
    private readonly ILoggerFactory _loggers;
    private readonly ILogger _log;

    /// <summary>Builds the provider over the real capture shim.</summary>
    public MacCaptureProvider(IAudioEngine audio, IPermissions permissions, ILoggerFactory? loggers = null)
        : this(audio, permissions, new MacCaptureNative(), new MacStreamOptions(), loggers)
    {
    }

    internal MacCaptureProvider(IAudioEngine audio, IPermissions permissions, IMacCaptureNative native, MacStreamOptions streamOptions, ILoggerFactory? loggers = null)
    {
        _audio = audio;
        _permissions = permissions;
        _native = native;
        _streamOptions = streamOptions;
        _loggers = loggers ?? NullLoggerFactory.Instance;
        _log = _loggers.CreateLogger<MacCaptureProvider>();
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
            try { targets.AddRange(MacProcessGroups.Pickable(_native.ListProcesses(), RunningApps(), _streamOptions.OwnPid)); }
            catch (InvalidOperationException ex) { _log.LogWarning(ex, "the audible apps could not be listed"); }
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

    /// <summary>The running apps, or none when they cannot be read (the audible ones are still listed).</summary>
    private IReadOnlyList<MacRunningApp> RunningApps()
    {
        try { return _native.ListApps(); }
        catch (InvalidOperationException ex)
        {
            _log.LogWarning(ex, "the running apps could not be listed");
            return [];
        }
    }

    /// <inheritdoc />
    public Task<PermissionState> CheckPermissionAsync(CaptureKind kind) =>
        _permissions.CheckAsync(kind == CaptureKind.InputDevice ? PermissionKind.Microphone : PermissionKind.SystemAudio);

    /// <inheritdoc />
    /// <exception cref="NotSupportedException">This kind of capture does not work here.</exception>
    /// <exception cref="InvalidOperationException">The OS refused the tap, or the app is not playing audio.</exception>
    public ICaptureStream Open(CaptureTarget target, CaptureOptions options)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(options);
        var support = Supports(target.Kind);
        if (!support.Supported) throw new NotSupportedException(support.Reason);
        return target.Kind switch
        {
            CaptureKind.InputDevice => new EngineInputCaptureStream(_audio, target.DisplayName, log: _loggers.CreateLogger<EngineInputCaptureStream>()),
            _ => new MacTapCaptureStream(_native, target, options, _streamOptions, log: _loggers.CreateLogger<MacTapCaptureStream>()),
        };
    }

    /// <inheritdoc />
    public int ReapLeftovers()
    {
        try
        {
            int reaped = _native.ReapDeadTaps();
            if (reaped > 0) _log.LogInformation("removed {Count} leftover capture taps from an earlier run", reaped);
            return reaped;
        }
        catch (Exception ex) when (ex is NotSupportedException or DllNotFoundException or EntryPointNotFoundException)
        {
            return 0;
        }
    }
}
