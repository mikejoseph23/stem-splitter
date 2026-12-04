using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Jobs;
using StemSplitter.Core.Library;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Core.Localization;

namespace StemSplitter.Core.Live;

/// <summary>
/// Runs live sessions for the commands. Starting: check the tier and the model, find the source and its permission,
/// pause file separation (so a file chunk never takes model time from a live window), open the capture, start the
/// session and hand it to the player, which switches to live mode and stops any file playback. Stopping reverses it:
/// the player leaves live mode, the session stops (and is kept when it keeps its stems), separation resumes and the file
/// track that was open before is opened again, paused where it was. One session at a time.
/// </summary>
/// <remarks>
/// The session's failure and its capture events are shown in the player state (<see cref="StemPlayer.FailLive"/> and
/// <see cref="StemPlayer.ReportLiveEvent"/>); the session itself stays until <see cref="StopAsync"/>, which cleans up
/// whatever state it is in.
/// </remarks>
public sealed class CaptureController : ICaptureControl, IDisposable
{
    /// <summary>The sentence when the OS has system audio capture switched off for the app.</summary>
    public static readonly string SystemAudioDeniedSentence = PlatformWording.SystemAudioDenied(PlatformWording.Current);

    private readonly ICaptureProvider _provider;
    private readonly LiveSessionFactory _factory;
    private readonly StemPlayer _player;
    private readonly IJobManager _jobs;
    private readonly IPermissions _permissions;
    private readonly ITierPolicySource _tier;
    private readonly ILogger _log;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile Active? _active;

    /// <summary>Builds the controller over the host's own player, job manager and capture provider.</summary>
    public CaptureController(
        ICaptureProvider provider,
        LiveSessionFactory factory,
        StemPlayer player,
        IJobManager jobs,
        IPermissions permissions,
        ITierPolicySource tier,
        ILogger<CaptureController>? logger = null)
    {
        _provider = provider;
        _factory = factory;
        _player = player;
        _jobs = jobs;
        _permissions = permissions;
        _tier = tier;
        _log = logger ?? NullLogger<CaptureController>.Instance;
    }

    /// <inheritdoc />
    public bool IsLive => _active is not null;

    /// <summary>The running session, or null. For tests and measurements.</summary>
    public LiveSession? Session => _active?.Session;

    // ------------------------------------------------------------------------------------------- sources

    /// <inheritdoc />
    public async Task<CaptureSourcesInfo> SourcesAsync(CancellationToken ct = default)
    {
        IReadOnlyList<CaptureTarget> targets;
        try { targets = await _provider.ListTargetsAsync().ConfigureAwait(false); }
        catch (NotSupportedException) { targets = []; }
        var system = _provider.Supports(CaptureKind.System);
        var systemAudio = system.Supported || _provider.Supports(CaptureKind.App).Supported
            ? await _provider.CheckPermissionAsync(CaptureKind.System).ConfigureAwait(false)
            : PermissionState.Unsupported;
        var input = _provider.Supports(CaptureKind.InputDevice);
        var microphone = input.Supported
            ? await _provider.CheckPermissionAsync(CaptureKind.InputDevice).ConfigureAwait(false)
            : PermissionState.Unsupported;
        var policy = _tier.Current;
        return new CaptureSourcesInfo(
            targets,
            _provider.Supports(CaptureKind.App),
            system,
            input,
            systemAudio,
            microphone,
            policy.LiveCapture ? null : policy.LiveCaptureReason ?? CoreText.Get("Live.Unavailable"));
    }

    // --------------------------------------------------------------------------------------------- start

    /// <inheritdoc />
    public async Task<CaptureStarted> StartAsync(CaptureRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_active is { } running)
                throw new PlayerRefusedException(CoreText.Format("Capture.AlreadyRunning", running.Session.SourceName));

            // Nothing is opened, muted or paused until everything that can refuse has had its say.
            await Task.Run(() => _factory.EnsureReady(), ct).ConfigureAwait(false);
            var source = await ResolveAsync(request, ct).ConfigureAwait(false);

            var previous = _player.Current is { Mode: PlayerMode.File, Track: { } track }
                ? new Previous(track.Id, _player.Current.Position)
                : null;

            IDisposable lease = await Task.Run(() => _jobs.Pause(), ct).ConfigureAwait(false);
            LiveSession? session = null;
            try
            {
                session = await Task.Run(() => OpenSession(request, source), CancellationToken.None).ConfigureAwait(false);
                var active = new Active(session, lease, previous)
                {
                    OnFailed = message => _player.FailLive(message),
                    OnChanged = e => _player.ReportLiveEvent(e),
                };
                session.Failed += active.OnFailed;
                session.CaptureChanged += active.OnChanged;
                _active = active;
                if (source.Kind == CaptureKind.InputDevice
                    || (source.Kind is { } kind && (_provider as ICaptureThroughAudioEngine)?.ReadsThroughAudioEngine(kind) == true))
                {
                    // The audio engine reads the input device for the capture (on Linux also a monitor source for the
                    // system's sound): ask the player to open that device with the output.
                    active.HeldInput = true;
                    _player.HoldInput(true, source.Target!.Id);
                }
                _player.EnterLive(session);
                // An event raised before the player was live (the capture saying it waits for the app) is shown now.
                if (session.LastCaptureEvent is { } early) _player.ReportLiveEvent(early);
                _log.LogInformation("capture started: {Source} ({Kind}), delay {Delay:0.00} s", session.SourceName, source.KindName, session.Delay.Seconds);
                return new CaptureStarted(session.SourceName, source.KindName, session.Delay.Seconds, session.KeepingStems, source.Muted);
            }
            catch
            {
                await UndoStartAsync(session, lease, previous).ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>What a request resolved to.</summary>
    private sealed record Source(CaptureKind? Kind, CaptureTarget? Target, string? SimulatePath, string KindName, bool Muted);

    private async Task<Source> ResolveAsync(CaptureRequest request, CancellationToken ct)
    {
        if (request.SimulatePath is { Length: > 0 } path)
        {
            if (!File.Exists(path)) throw new PlayerRefusedException(CoreText.Format("Command.NoFile", path));
            return new Source(null, null, path, "simulate", Muted: false);
        }
        var kind = request.Kind ?? throw new PlayerRefusedException(CoreText.Get("Capture.SayWhatPlain"));

        var support = _provider.Supports(kind);
        if (!support.Supported) throw new PlayerRefusedException(support.Reason ?? CoreText.Get("Capture.KindUnsupported"));

        var targets = await _provider.ListTargetsAsync().ConfigureAwait(false);
        var target = Find(targets, kind, request);
        await RequirePermissionAsync(kind, ct).ConfigureAwait(false);
        return new Source(kind, target, null, KindName(kind), Muted: (_provider as ICaptureMuting)?.SilencesSource(kind) ?? true);
    }

    private static CaptureTarget Find(IReadOnlyList<CaptureTarget> targets, CaptureKind kind, CaptureRequest request)
    {
        var ofKind = targets.Where(t => t.Kind == kind).ToList();
        if (kind == CaptureKind.System)
            return ofKind.FirstOrDefault() ?? throw new PlayerRefusedException(CoreText.Get("Capture.SystemUnsupported"));

        string? id = request.Id, name = request.Name;
        var match = id is null ? null : ofKind.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.Ordinal));
        if (match is null && (name ?? id) is { Length: > 0 } wanted)
        {
            var exact = ofKind.Where(t => string.Equals(t.DisplayName, wanted, StringComparison.OrdinalIgnoreCase)
                                          || string.Equals(t.Id, wanted, StringComparison.OrdinalIgnoreCase)).ToList();
            var partial = ofKind.Where(t => t.DisplayName.Contains(wanted, StringComparison.OrdinalIgnoreCase)).ToList();
            match = exact.Count == 1 ? exact[0] : exact.Count == 0 && partial.Count == 1 ? partial[0] : null;
            if (match is null && (exact.Count > 1 || partial.Count > 1))
                throw new PlayerRefusedException(CoreText.Format(kind == CaptureKind.App ? "Capture.Ambiguous.App" : "Capture.Ambiguous.Input",
                    wanted, string.Join(", ", (exact.Count > 1 ? exact : partial).Select(t => t.DisplayName))));
        }
        if (match is not null) return match;

        string asked = name ?? id ?? "that";
        string available = ofKind.Count == 0
            ? CoreText.Get(kind == CaptureKind.App ? "Capture.NoApps" : "Capture.NoInputs")
            : CoreText.Format("Capture.Available", string.Join(", ", ofKind.Select(t => t.DisplayName)));
        throw new PlayerRefusedException(CoreText.Format(kind == CaptureKind.App ? "Capture.NoSuch.App" : "Capture.NoSuch.Input", asked, available));
    }


    private static string KindName(CaptureKind kind) => kind switch
    {
        CaptureKind.App => "app",
        CaptureKind.System => "system",
        _ => "input",
    };

    private async Task RequirePermissionAsync(CaptureKind kind, CancellationToken ct)
    {
        var state = await _provider.CheckPermissionAsync(kind).ConfigureAwait(false);
        if (state == PermissionState.NotDetermined)
        {
            // Asking shows the OS prompt, which the OS attributes to the process that asks: only the app bundle gets one.
            var permission = kind == CaptureKind.InputDevice ? PermissionKind.Microphone : PermissionKind.SystemAudio;
            if (_permissions.Supports(permission).Supported)
            {
                _log.LogInformation("asking for the {Permission} permission", permission);
                state = await _permissions.RequestAsync(permission).ConfigureAwait(false);
            }
        }
        ct.ThrowIfCancellationRequested();
        if (state is PermissionState.Denied or PermissionState.NotDetermined)
            throw new PlayerRefusedException(kind == CaptureKind.InputDevice ? InputMonitor.DeniedSentence : SystemAudioDeniedSentence);
    }

    private LiveSession OpenSession(CaptureRequest request, Source source)
    {
        if (source.SimulatePath is { } path)
            return _factory.StartSimulated(path, keepStems: request.KeepStems);

        var stream = _provider.Open(source.Target!, new CaptureOptions(MuteSource: true));
        // The session owns the stream from here: it stops it and releases the mute when it is disposed.
        return _factory.Start(stream, source.Target!.DisplayName, request.KeepStems);
    }

    private async Task UndoStartAsync(LiveSession? session, IDisposable lease, Previous? previous)
    {
        var active = _active;
        _active = null;
        if (active is not null) Detach(active);
        try
        {
            _player.ExitLive();
            if (active is { HeldInput: true }) _player.HoldInput(false);
        }
        catch (Exception ex) { _log.LogDebug(ex, "leaving live mode after a failed start"); }
        if (session is not null)
        {
            await Task.Run(() =>
            {
                try { session.Dispose(); }
                catch (Exception ex) { _log.LogWarning(ex, "the session could not be released after a failed start"); }
            }).ConfigureAwait(false);
        }
        lease.Dispose();
        if (previous is not null && active is not null) await RestoreAsync(previous).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------------------------------------- stop

    /// <inheritdoc />
    public async Task<CaptureStopped> StopAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var active = _active ?? throw new PlayerRefusedException(CoreText.Get("Capture.NoneRunning"));
            return await FinishAsync(active, restorePrevious: true).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Stops a running session at shutdown: it is kept when it keeps its stems, and the file track is not reopened.
    /// Never throws. Does nothing when no session runs.
    /// </summary>
    public async Task ShutDownAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_active is not { } active) return;
            try { await FinishAsync(active, restorePrevious: false).ConfigureAwait(false); }
            catch (Exception ex) { _log.LogWarning(ex, "the live session could not be finished at shutdown"); }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<CaptureStopped> FinishAsync(Active active, bool restorePrevious)
    {
        _active = null;
        Detach(active);
        var session = active.Session;
        string source = session.SourceName;
        TrackInfo? kept = null;
        Exception? failure = null;
        LiveSessionStats stats = session.Stats;
        try
        {
            _player.ExitLive();
            if (active.HeldInput) _player.HoldInput(false);
            // The last windows run and a kept session is written out as a library track: this takes a while.
            kept = await Task.Run(() => session.Stop()).ConfigureAwait(false);
            stats = session.Stats;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            failure = ex; // the player and the model are still put back below
        }
        finally
        {
            await Task.Run(() =>
            {
                try { session.Dispose(); }
                catch (Exception ex) { _log.LogWarning(ex, "the capture could not be released cleanly"); }
            }).ConfigureAwait(false);
            active.Lease.Dispose();
        }

        string? restored = null;
        if (restorePrevious && active.Previous is { } previous && await RestoreAsync(previous).ConfigureAwait(false))
            restored = previous.TrackId;
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        _log.LogInformation("capture stopped: {Source}, {Seconds:0.0} s, kept: {Kept}", source, (double)stats.CapturedSamples / session.SampleRate, kept?.Id ?? "no");
        return new CaptureStopped(source, (double)stats.CapturedSamples / session.SampleRate, stats.LateWindows, kept, restored);
    }

    /// <summary>Opens the file track that was open before the capture, paused where it was. False when that is no longer possible.</summary>
    private async Task<bool> RestoreAsync(Previous previous)
    {
        try
        {
            var track = await _player.LoadTrackAsync(previous.TrackId).ConfigureAwait(false);
            if (track is null) return false;
            if (previous.Position > 0.05 && previous.Position < track.Duration) _player.Seek(previous.Position);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.LogInformation(ex, "the track that was open before the capture could not be opened again");
            return false;
        }
    }

    private static void Detach(Active active)
    {
        active.Session.Failed -= active.OnFailed;
        active.Session.CaptureChanged -= active.OnChanged;
    }

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();

    private sealed record Previous(string TrackId, double Position);

    private sealed class Active
    {
        public Active(LiveSession session, IDisposable lease, Previous? previous)
        {
            Session = session;
            Lease = lease;
            Previous = previous;
        }

        public LiveSession Session { get; }
        public IDisposable Lease { get; }
        public Previous? Previous { get; }
        public required Action<string> OnFailed { get; init; }
        public required Action<CaptureEvent> OnChanged { get; init; }

        /// <summary>True when the player was asked to keep an input device open for this capture.</summary>
        public bool HeldInput { get; set; }
    }
}
