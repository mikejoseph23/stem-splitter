using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Jobs;
using StemSplitter.Core.Library;
using StemSplitter.Core.Live;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Core.Settings;
using StemSplitter.Hosting.Api;
using StemSplitter.Hosting.Control;

namespace StemSplitter.Hosting;

/// <summary>How the <see cref="AppHost"/> starts and stops.</summary>
public sealed record AppHostOptions
{
    /// <summary>
    /// The tier policy to use instead of measuring the machine. Tests set this; so does a host built with fakes, which
    /// otherwise has no real clock to measure with (it gets the GPU policy).
    /// </summary>
    public TierPolicy? TierPolicy { get; init; }

    /// <summary>How long a stop waits for the job worker to finish the chunk it is on.</summary>
    public TimeSpan ShutdownTimeout { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// The running app: builds the container (<see cref="StemSplitterHost"/>), starts the library, the job worker, the
/// model engine and the player, and shuts all of it down cleanly. The app, the headless <c>stem-splitter host</c> and the
/// tests start from here; the container itself has no lifecycle.
/// </summary>
/// <remarks>
/// <para><b>Start.</b> The model is loaded (the registry picks the engine; Core ML on macOS with a Python fallback) and
/// the tier is read from the saved calibration or measured (a few seconds, once per machine, engine and model); then the
/// job worker and the player's feeder thread start. A host with no model installed still starts: it lists, opens and
/// plays tracks that are already separated, answers <c>doctor</c> and <c>models.install</c>, and a job that needs the
/// model fails as an error event for that track with the readable reason (<see cref="ModelProblem"/> has it). The audio
/// device is not opened until a track is played. Meanwhile, if the person shares the songs, those in the older folder are moved into the shared library
/// (<see cref="LibraryMover"/>, the window app and the headless host only).</para>
/// <para><b>Stop.</b> The player pauses and closes the device, the job worker finishes the chunk it is on (every chunk is
/// either fully committed or not flagged, so <c>meta.json</c> is consistent) and stops, writer locks are released,
/// and settings waiting for their delayed write are flushed. Safe to call more than once.</para>
/// </remarks>
public sealed class AppHost : IAsyncDisposable
{
    private readonly AppHostOptions _options;
    private readonly object _gate = new();
    private bool _started;
    private bool _stopped;
    private Task _liveRecovery = Task.CompletedTask;
    private LibraryMover? _mover;

    /// <summary>How long the start waits for the older songs, so that the first list has them. Renaming takes far less; copying goes on.</summary>
    private static readonly TimeSpan MoveHeadStart = TimeSpan.FromSeconds(2);

    /// <summary>Wraps a built host. The AppHost owns it and disposes it.</summary>
    public AppHost(StemSplitterHost host, AppHostOptions? options = null)
    {
        Host = host;
        _options = options ?? new AppHostOptions();
    }

    /// <summary>Builds the container for <paramref name="hostOptions"/> and wraps it. Nothing runs until <see cref="StartAsync"/>.</summary>
    public static AppHost Create(HostOptions hostOptions, AppHostOptions? options = null) =>
        new(StemSplitterHost.Create(hostOptions), options);

    /// <summary>The container.</summary>
    public StemSplitterHost Host { get; }

    /// <summary>The player: load, transport, mixer, state.</summary>
    public IPlayer Player => Host.Get<IPlayer>();

    /// <summary>The job manager (one worker).</summary>
    public JobManager Jobs => Host.Get<JobManager>();

    /// <summary>The stem library.</summary>
    public StemLibrary Library => Host.Get<StemLibrary>();

    /// <summary>The user's settings.</summary>
    public SettingsStore Settings => Host.Get<SettingsStore>();

    /// <summary>The command bus: every command, in-process.</summary>
    public ICommandBus Commands => Host.Get<ICommandBus>();

    /// <summary>The control server. <see cref="ControlServer.StartAsync"/> opens the socket; the host (not <see cref="StartAsync"/>) decides when.</summary>
    public ControlServer Control => Host.Get<ControlServer>();

    /// <summary>The local API for Play Music Online; off except in the window app. <see cref="StartWithControlAsync"/> starts it.</summary>
    public LocalApiServer Api => Host.Get<LocalApiServer>();

    /// <summary>What the machine's tier allows; <see cref="TierPolicy.Unmeasured"/> until <see cref="StartAsync"/> has run.</summary>
    public TierPolicy Tier => Host.Get<ITierPolicySource>().Current;

    /// <summary>True between a finished <see cref="StartAsync"/> and <see cref="StopAsync"/>.</summary>
    public bool IsRunning
    {
        get { lock (_gate) return _started && !_stopped; }
    }

    /// <summary>
    /// Why the model could not be loaded at startup (one sentence), or null when it loaded. Installing a model with
    /// <c>models.install</c> loads it and clears this.
    /// </summary>
    public string? ModelProblem => Host.Get<EngineReadiness>().Problem;

    /// <summary>
    /// The startup pass over <c>.live-*</c> folders a crash left in the library root: a folder with enough finished audio
    /// is finalized as a kept session, anything else is removed. It runs in the background after <see cref="StartAsync"/>;
    /// this task completes when it is done (and never fails).
    /// </summary>
    public Task LiveRecovery => _liveRecovery;

    /// <summary>Starts everything. Idempotent.</summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_stopped, this);
            if (_started) return;
            _started = true;
        }

        try
        {
            var jobs = await Task.Run(() => Host.Get<JobManager>(), ct).ConfigureAwait(false);
            _ = Host.Get<StemLibrary>();
            if (Host.Options.MovesSongs && !Host.Options.Demo) Host.Get<LibrarySharing>().Restore();
            _mover = Host.Get<LibraryMover>();
            _mover.Start();
            var headStart = Task.WhenAny(_mover.FirstLook, Task.Delay(MoveHeadStart, ct));

            await ApplyTierAsync(ct).ConfigureAwait(false);
            await headStart.ConfigureAwait(false);

            jobs.Start();
            Host.Get<StemPlayer>().Start();
            _liveRecovery = RecoverLiveSessionsAsync();
            Host.Get<ILogger<AppHost>>().LogInformation("started");
        }
        catch
        {
            _mover?.Stop();
            lock (_gate) _started = false;
            throw;
        }
    }

    private Task RecoverLiveSessionsAsync()
    {
        var recovery = Host.Get<LiveSessionRecovery>();
        var log = Host.Get<ILogger<AppHost>>();
        return Task.Run(() =>
        {
            try { recovery.Run(); }
            catch (Exception ex) { log.LogWarning(ex, "unfinished live sessions could not be recovered"); }
            // What an earlier run left in the OS: on a Mac, public capture taps whose creating process is gone.
            try { (Host.Get<ICaptureProvider>() as ICaptureCleanup)?.ReapLeftovers(); }
            catch (Exception ex) { log.LogWarning(ex, "leftover capture taps could not be removed"); }
        });
    }

    /// <summary>
    /// Starts what a foreground process needs (the window app, the headless host): refuses to run beside another copy,
    /// opens the local API (before the model loads, so it can answer that the app is starting; a failure there never stops
    /// the app), starts everything, then opens the control socket so other terminals and tools can drive this one.
    /// </summary>
    /// <exception cref="ControlEndpointException">Another copy is running on the same data folder. The host has not been started.</exception>
    public async Task StartWithControlAsync(CancellationToken ct = default)
    {
        try { await Control.EnsureFreeAsync(ct).ConfigureAwait(false); } // a second copy must not load a second model
        catch (ControlEndpointException ex)
        {
            Host.Get<ILogger<AppHost>>().LogWarning(ex, "not started: another copy runs on the same data folder");
            throw;
        }
        Api.Start();
        try
        {
            await StartAsync(ct).ConfigureAwait(false);
            await Control.StartAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            await Api.DisposeAsync().ConfigureAwait(false); // an app that did not start must not be found
            throw;
        }
    }

    /// <summary>
    /// The app head's lifecycle hook: call once, on the UI thread, as soon as the UI framework is running (Avalonia's
    /// <c>OnFrameworkInitializationCompleted</c>). Starts every <see cref="IStartsWithUi"/> the host registered (the
    /// updater, for the app only). Independent of <see cref="StartAsync"/>: an update check must not wait for the model.
    /// </summary>
    public void StartWithUi()
    {
        Host.Get<ILogger<AppHost>>().LogInformation("Stem Splitter {Version} starts on {System}, {Architecture}",
            BuildSettings.AppVersion(typeof(AppHost).Assembly), Environment.OSVersion.ToString(), RuntimeInformation.ProcessArchitecture);
        foreach (var service in Host.Services.GetServices<IStartsWithUi>())
        {
            try { service.StartWithUi(); }
            catch (Exception ex) { Host.Get<ILogger<AppHost>>().LogWarning(ex, "{Service} could not start with the UI", service.GetType().Name); }
        }
    }

    /// <summary>
    /// Loads the model and sets the tier: loading takes a fraction of a second with a compiled Core ML cache and a few
    /// seconds otherwise, and the measurement runs with the job worker idle. No model is not an error here.
    /// </summary>
    private async Task ApplyTierAsync(CancellationToken ct)
    {
        if (_options.TierPolicy is not null)
        {
            Host.Get<TierPolicyHolder>().Set(_options.TierPolicy);
            return;
        }
        try
        {
            await Host.Get<IEngineReadiness>().EnsureAsync(ct).ConfigureAwait(false);
        }
        catch (EngineException ex)
        {
            Host.Get<ILogger<AppHost>>().LogWarning(ex, "starting without a model");
        }
    }

    /// <summary>Shuts down in order (player, job worker, settings). Idempotent; the container stays alive until <see cref="DisposeAsync"/>.</summary>
    public async Task StopAsync()
    {
        bool started;
        lock (_gate)
        {
            if (_stopped) return;
            _stopped = true;
            started = _started;
        }
        var log = Host.Get<ILogger<AppHost>>();
        long since = Stopwatch.GetTimestamp();
        log.LogInformation("stopping");
        await Task.Run(() =>
        {
            // The player first, so nothing is feeding the device while it closes; then the worker, which finishes the
            // chunk it is on and releases its writer locks; then the settings, which may still hold a delayed write.
            // A host that never started has nothing running, and resolving the player would load the model.
            Host.Get<LocalApiServer>().DisposeAsync().AsTask().GetAwaiter().GetResult(); // no new requests while shutting down
            if (started)
            {
                Host.Get<ControlServer>().DisposeAsync().AsTask().GetAwaiter().GetResult(); // no new commands while shutting down
                // A running capture ends first: a session that keeps its stems is written out as a library track, and
                // the original sound is given back. Then nothing is feeding the device while it closes.
                Host.Get<CaptureController>().ShutDownAsync().GetAwaiter().GetResult();
                _liveRecovery.GetAwaiter().GetResult();
                Host.Get<SharingRestart>().Dispose(); // it is closing already
                _mover?.Stop();
                Host.Get<StemPlayer>().Dispose();
                Host.Get<JobManager>().Stop(_options.ShutdownTimeout);
            }
            try { Host.Get<SettingsStore>().Flush(); }
            catch (SettingsFileException ex) { Host.Get<ILogger<AppHost>>().LogWarning(ex, "settings could not be saved at shutdown"); }
        }).ConfigureAwait(false);
        log.LogInformation("stopped after {Seconds:0.0} s", Stopwatch.GetElapsedTime(since).TotalSeconds);
    }

    /// <summary>Stops, then disposes the container (which releases the library and closes the audio engine).</summary>
    public async ValueTask DisposeAsync()
    {
        try { await StopAsync().ConfigureAwait(false); }
        finally { await Host.DisposeAsync().ConfigureAwait(false); }
    }
}
