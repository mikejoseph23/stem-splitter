using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Updates;

/// <summary>Timing and environment for <see cref="FeedUpdates"/>. Tests shorten the delays.</summary>
public sealed record FeedUpdatesOptions
{
    /// <summary>How long after the UI starts the first automatic check runs (it never competes with startup).</summary>
    public TimeSpan FirstCheckDelay { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>How often automatic checks run (the Mac's Sparkle interval: one day).</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromDays(1);

    /// <summary>How long a feed request may take.</summary>
    public TimeSpan FeedTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The running OS's version, compared with a release's minimum; null reads it from the OS.</summary>
    public Version? OsVersion { get; init; }
}

/// <summary>
/// Updates from a signed <c>latest-&lt;rid&gt;.json</c> feed (<c>distribution-plan.md</c>, W5 and L2): the Windows app's
/// updater (Authenticode, MSI) and the Linux AppImage's (Ed25519 from the feed, the file replaced in place), each with
/// its own <see cref="IInstallerTrust"/> and <see cref="IInstallerLauncher"/>. Registered for the app only.
/// </summary>
/// <remarks>
/// <para><b>Flow.</b> A check reads the feed; a release whose build number is higher than this build's (and whose
/// minimum OS this machine meets) is downloaded into <c>&lt;data&gt;/updates/</c>, its size and SHA-256 checked against the
/// feed and its signature checked by <see cref="IInstallerTrust"/> (Authenticode on Windows, Ed25519 on Linux, pinned by
/// <see cref="UpdateChannel.Publisher"/>). A file that fails any check is deleted. A verified installer runs when the app
/// quits (<see cref="Dispose"/>, which the app's host calls on the way out), so a session is never interrupted: the
/// counterpart of Sparkle's install-on-quit.</para>
/// <para><b>Checks.</b> With automatic checks on (the default), one runs <see cref="FeedUpdatesOptions.FirstCheckDelay"/>
/// after the UI starts when the last one is a day old, then daily. "Check for Updates…" runs one now. Either way an
/// update downloads by itself, so <see cref="AutomaticDownloads"/> follows <see cref="AutomaticChecks"/>. The setting
/// and the last check's time are kept in <c>&lt;data&gt;/updates/updates.json</c>.</para>
/// <para><b>Threads.</b> Checks run on the thread pool; <see cref="StatusChanged"/> is raised there.</para>
/// </remarks>
public sealed class FeedUpdates : IUpdateService, IStartsWithUi, IDisposable
{
    /// <summary>A dev build (no <c>update.json</c> beside the program) has no feed: the Mac's sentence.</summary>
    public const string NoFeedReason = "This build has no update feed.";

    /// <summary>The folder under the data root that holds downloads, the install log and the settings.</summary>
    public const string FolderName = "updates";

    private const string SettingsFileName = "updates.json";
    private const string DownloadPrefix = "update-";

    private readonly UpdateChannel? _channel;
    private readonly string? _channelProblem;
    private readonly IInstallerTrust _trust;
    private readonly IInstallerLauncher _launcher;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly FeedUpdatesOptions _options;
    private readonly string _folder;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _stopping = new();
    private Settings? _settings;
    private bool _started;
    private bool _disposed;
    private bool _installLaunched;
    private ITimer? _timer;
    private Task? _cycle;
    private Pending? _pending;

    /// <summary>The updater for the program's channel (null for a dev build; <paramref name="channelProblem"/> when its file is unusable).</summary>
    public FeedUpdates(UpdateChannel? channel, IAppPaths paths, IInstallerTrust trust, IInstallerLauncher launcher,
        HttpClient? http = null, TimeProvider? time = null, ILogger<FeedUpdates>? logger = null,
        FeedUpdatesOptions? options = null, string? channelProblem = null)
    {
        _channel = channel;
        _channelProblem = channelProblem;
        _trust = trust;
        _launcher = launcher;
        _ownsHttp = http is null;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        _time = time ?? TimeProvider.System;
        _logger = logger ?? (ILogger)NullLogger.Instance;
        _options = options ?? new FeedUpdatesOptions();
        _folder = Path.Combine(paths.DataRoot, FolderName);
    }

    /// <summary>Reads the program folder's channel for the host: the channel, or null and the reason it is unusable (null for a dev build).</summary>
    public static UpdateChannel? ReadChannel(string programFolder, out string? problem)
    {
        problem = null;
        try { return UpdateChannel.FromProgramFolder(programFolder); }
        catch (UpdateFeedException ex)
        {
            problem = ex.Message;
            return null;
        }
    }

    /// <summary>The folder that holds downloads and the settings.</summary>
    public string Folder => _folder;

    /// <inheritdoc />
    public Capability Availability
    {
        get
        {
            if (_channelProblem is not null) return Capability.No(_channelProblem);
            if (_channel is null) return Capability.No(NoFeedReason);
            if (_channel.RequireSignature && !_trust.Availability.Supported) return _trust.Availability;
            if (!_launcher.Availability.Supported) return _launcher.Availability;
            return Capability.Yes;
        }
    }

    private bool Running
    {
        get { lock (_gate) return _started && !_disposed; }
    }

    /// <summary>Starts the schedule and clears installers this build has already installed. Does nothing when unavailable.</summary>
    public void StartWithUi()
    {
        if (!Availability.Supported) return;
        lock (_gate)
        {
            if (_started || _disposed) return;
            _started = true;
        }
        try { CleanUp(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _logger.LogDebug("update folder clean-up: {Message}", ex.Message); }
        Schedule();
    }

    /// <inheritdoc />
    public async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        if (!Running) return null;
        var item = await FetchAsync(ct).ConfigureAwait(false);
        return WhyNotOffered(item) is null ? new UpdateInfo(item.Version, item.Url) : null;
    }

    /// <inheritdoc />
    public bool CanCheckInteractively
    {
        get { lock (_gate) return _started && !_disposed && _cycle is not { IsCompleted: false }; }
    }

    /// <inheritdoc />
    public void CheckInteractively()
    {
        if (!Running) throw new InvalidOperationException(Availability.Reason ?? "The updater has not started yet.");
        _ = StartCycle();
    }

    /// <inheritdoc />
    public bool AutomaticChecks
    {
        get => Availability.Supported && LoadSettings().AutomaticChecks;
        set
        {
            if (!Availability.Supported) return;
            lock (_gate)
            {
                var s = LoadSettings();
                if (s.AutomaticChecks == value) return;
                _settings = s with { AutomaticChecks = value };
                SaveSettings(_settings);
            }
            Schedule();
        }
    }

    /// <summary>An update found by a check always downloads by itself and installs on quit, so this follows <see cref="AutomaticChecks"/>.</summary>
    public bool AutomaticDownloads => AutomaticChecks;

    /// <inheritdoc />
    public event EventHandler<UpdateStatus>? StatusChanged;

    /// <summary>The verified installer that runs when the app quits, or null.</summary>
    public string? PendingInstaller
    {
        get { lock (_gate) return _pending?.Path; }
    }

    /// <summary>A check cycle: the same one the schedule and "Check for Updates…" start. Completes when it is over.</summary>
    public Task StartCycle()
    {
        lock (_gate)
        {
            if (!_started || _disposed) return Task.CompletedTask;
            if (_cycle is { IsCompleted: false } running) return running;
            return _cycle = Task.Run(RunCycleAsync);
        }
    }

    /// <summary>
    /// The app is quitting: stops the schedule and any download, and starts the verified installer, if there is one, once
    /// this process has exited.
    /// </summary>
    public void Dispose()
    {
        Pending? pending;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
            pending = _installLaunched ? null : _pending;
            _installLaunched = pending is not null;
        }
        _stopping.Cancel();
        if (pending is not null)
        {
            try
            {
                _launcher.InstallAfterExit(pending.Path, Path.Combine(_folder, $"install-{pending.Item.Build}.log"));
                _logger.LogInformation("installing version {Version} (build {Build}) once the app has exited", pending.Item.Version, pending.Item.Build);
                Raise(new UpdateStatus(UpdateStatusKind.WillInstall, Version: pending.Item.Version));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "the update to {Version} could not be started", pending.Item.Version);
            }
        }
        if (_ownsHttp) _http.Dispose();
    }

    private void Schedule()
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
            if (!_started || _disposed || !LoadSettings().AutomaticChecks) return;
            var due = _options.FirstCheckDelay;
            if (LoadSettings().LastCheck is { } last)
            {
                var next = last + _options.Interval - _time.GetUtcNow();
                if (next > due) due = next;
            }
            _timer = _time.CreateTimer(_ => StartCycle(), null, due, _options.Interval);
        }
    }

    private async Task RunCycleAsync()
    {
        var ct = _stopping.Token;
        try
        {
            var item = await FetchAsync(ct).ConfigureAwait(false);
            lock (_gate)
            {
                _settings = LoadSettings() with { LastCheck = _time.GetUtcNow() };
                SaveSettings(_settings);
            }
            if (WhyNotOffered(item) is { } why)
            {
                Raise(new UpdateStatus(UpdateStatusKind.UpToDate, Message: why.Length == 0 ? null : why));
                return;
            }
            Raise(new UpdateStatus(UpdateStatusKind.Found, Version: item.Version));
            string path = await DownloadAsync(item, ct).ConfigureAwait(false);
            if (_channel!.RequireSignature && _trust.Check(path, _channel.Publisher!, item) is { } distrust)
            {
                TryDelete(path);
                throw new InvalidOperationException($"{distrust} The download was deleted.");
            }
            lock (_gate) _pending = new Pending(item, path);
            _logger.LogInformation("version {Version} (build {Build}) downloaded and verified; it installs when the app quits", item.Version, item.Build);
            Raise(new UpdateStatus(UpdateStatusKind.Downloaded, Version: item.Version));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // the app is quitting
        }
        catch (Exception ex) when (ex is InvalidOperationException or UpdateFeedException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("update check failed: {Message}", ex.Message);
            Raise(new UpdateStatus(UpdateStatusKind.Failed, Message: ex.Message));
        }
        finally
        {
            if (!ct.IsCancellationRequested) Raise(new UpdateStatus(UpdateStatusKind.Finished));
        }
    }

    /// <summary>Null when <paramref name="item"/> is offered; otherwise why not ("" when it is simply not newer).</summary>
    private string? WhyNotOffered(UpdateFeedItem item)
    {
        if (item.Build <= _channel!.Build) return "";
        var os = _options.OsVersion ?? Environment.OSVersion.Version;
        if (item.MinimumOsVersion is { } min && os < min)
            return $"Version {item.Version} needs a newer operating system ({min} or later); this computer has {os}.";
        return null;
    }

    private async Task<UpdateFeedItem> FetchAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_options.FeedTimeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _channel!.Feed);
            request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
            using var response = await _http.SendAsync(request, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"The update feed answered {(int)response.StatusCode} {response.ReasonPhrase}.");
            string json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            return UpdateFeedItem.Parse(json);
        }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException($"The update feed could not be reached ({ex.Message}).", ex);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException("The update feed did not answer in time.");
        }
    }

    /// <summary>Downloads the installer (or reuses an earlier, complete download) and checks its size and SHA-256.</summary>
    private async Task<string> DownloadAsync(UpdateFeedItem item, CancellationToken ct)
    {
        Directory.CreateDirectory(_folder);
        string final = Path.Combine(_folder, $"{DownloadPrefix}{item.Build}{_launcher.Extension}");
        if (File.Exists(final) && new FileInfo(final).Length == item.Size && await Sha256Async(final, ct).ConfigureAwait(false) == item.Sha256)
            return final;

        string part = final + ".part";
        long written = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            using var response = await _http.GetAsync(item.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.Forbidden
                    ? $"The update's download is gone from the server ({(int)response.StatusCode})."
                    : $"The update's download answered {(int)response.StatusCode} {response.ReasonPhrase}.");
            await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (var target = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                var buffer = new byte[1 << 16];
                int read;
                while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    written += read;
                    if (written > item.Size) throw new InvalidOperationException($"The update's download is larger than the {item.Size} bytes the feed gives.");
                    hash.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                }
            }
            if (written != item.Size)
                throw new InvalidOperationException($"The update's download ended after {written} of {item.Size} bytes.");
            if (Convert.ToHexStringLower(hash.GetHashAndReset()) != item.Sha256)
                throw new InvalidOperationException("The update's download does not match the SHA-256 in the feed.");
            File.Move(part, final, overwrite: true);
            return final;
        }
        catch (HttpRequestException ex)
        {
            TryDelete(part);
            throw new InvalidOperationException($"The update could not be downloaded ({ex.Message}).", ex);
        }
        catch
        {
            TryDelete(part);
            throw;
        }
    }

    private static async Task<string> Sha256Async(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));
    }

    /// <summary>Deletes downloads of builds this one already is (or is newer than), unfinished downloads, and old install logs.</summary>
    private void CleanUp()
    {
        if (!Directory.Exists(_folder)) return;
        foreach (var file in Directory.EnumerateFiles(_folder))
        {
            string name = Path.GetFileName(file);
            if (name.EndsWith(".part", StringComparison.Ordinal)) { TryDelete(file); continue; }
            string? number = name.StartsWith(DownloadPrefix, StringComparison.Ordinal) ? name[DownloadPrefix.Length..]
                : name.StartsWith("install-", StringComparison.Ordinal) ? name["install-".Length..] : null;
            if (number is null) continue;
            int dot = number.IndexOf('.');
            if (dot > 0 && long.TryParse(number[..dot], out long build) && build <= _channel!.Build) TryDelete(file);
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a later clean-up removes it */ }
    }

    private Settings LoadSettings()
    {
        lock (_gate)
        {
            if (_settings is not null) return _settings;
            try
            {
                string path = Path.Combine(_folder, SettingsFileName);
                if (File.Exists(path) && JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), SettingsJson) is { } read)
                    return _settings = read;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                _logger.LogWarning("update settings could not be read, using the defaults: {Message}", ex.Message);
            }
            return _settings = new Settings();
        }
    }

    private void SaveSettings(Settings settings)
    {
        try
        {
            Directory.CreateDirectory(_folder);
            string path = Path.Combine(_folder, SettingsFileName);
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(settings, SettingsJson));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("update settings could not be saved: {Message}", ex.Message);
        }
    }

    private void Raise(UpdateStatus status)
    {
        try { StatusChanged?.Invoke(this, status); }
        catch (Exception ex) { _logger.LogWarning(ex, "an update status handler failed"); }
    }

    private static readonly JsonSerializerOptions SettingsJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>What <c>updates.json</c> keeps (UTC).</summary>
    private sealed record Settings(bool AutomaticChecks = true, DateTimeOffset? LastCheck = null);

    private sealed record Pending(UpdateFeedItem Item, string Path);
}
