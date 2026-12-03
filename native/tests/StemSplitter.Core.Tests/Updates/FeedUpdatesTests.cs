using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Tests.Models;
using StemSplitter.Core.Updates;

namespace StemSplitter.Core.Tests.Updates;

/// <summary>
/// The latest.json updater (W5): what it offers, what it refuses to keep, and that a verified installer runs only when the
/// app quits. A loopback server plays the download host; the signature check and the installer are fakes (the real ones
/// are Windows-only).
/// </summary>
public class FeedUpdatesTests : IDisposable
{
    private const string Publisher = "Interapp Development, Inc.";
    private readonly ModelTestPaths _paths = new();
    private readonly FeedServer _server = new();
    private readonly FakeTrust _trust = new();
    private readonly FakeLauncher _launcher = new();
    private readonly byte[] _msi = ModelTestData.Bytes(200_000, seed: 3);

    public void Dispose()
    {
        _server.Dispose();
        _paths.Dispose();
    }

    private UpdateChannel Channel(long build = 3, bool requireSignature = true) =>
        new(new Uri(_server.Prefix + "latest-win-x64.json"), "1.1.0", build, requireSignature ? Publisher : null, requireSignature);

    private FeedUpdates Updates(UpdateChannel? channel, FeedUpdatesOptions? options = null) =>
        new(channel, _paths, _trust, _launcher, options: options ?? new FeedUpdatesOptions { FirstCheckDelay = TimeSpan.FromHours(1) });

    private void Publish(long build, string version = "1.1.1", byte[]? body = null, string? sha = null, long? size = null, string? minimumOs = null)
    {
        body ??= _msi;
        _server.Files["StemSplitter-" + version + "-x64.msi"] = body;
        string min = minimumOs is null ? "" : $",\"minimumOsVersion\":\"{minimumOs}\"";
        _server.Files["latest-win-x64.json"] = Encoding.UTF8.GetBytes(
            $"{{\"format\":1,\"version\":\"{version}\",\"build\":{build},\"url\":\"{_server.Prefix}StemSplitter-{version}-x64.msi\"," +
            $"\"sha256\":\"{sha ?? Convert.ToHexStringLower(SHA256.HashData(body))}\",\"size\":{size ?? body.Length}{min}}}");
    }

    private static async Task<List<UpdateStatus>> Cycle(FeedUpdates updates)
    {
        var seen = new ConcurrentQueue<UpdateStatus>();
        updates.StatusChanged += (_, s) => seen.Enqueue(s);
        updates.StartWithUi();
        Assert.True(updates.CanCheckInteractively);
        updates.CheckInteractively();
        await updates.StartCycle().WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        return seen.ToList();
    }

    [Fact]
    public void A_dev_build_has_no_feed_and_a_broken_channel_file_says_why()
    {
        using var dev = Updates(null);
        Assert.Equal(FeedUpdates.NoFeedReason, dev.Availability.Reason);
        dev.StartWithUi();
        Assert.False(dev.CanCheckInteractively);
        Assert.False(dev.AutomaticChecks);
        Assert.Throws<InvalidOperationException>(dev.CheckInteractively);

        using var broken = new FeedUpdates(null, _paths, _trust, _launcher, channelProblem: "This build's update settings are not valid JSON.");
        Assert.Equal("This build's update settings are not valid JSON.", broken.Availability.Reason);
    }

    [Fact]
    public void A_signed_channel_is_unavailable_where_signatures_cannot_be_checked()
    {
        _trust.Availability = Capability.No("Checking an installer's signature needs Windows.");
        using var updates = Updates(Channel());
        Assert.Equal("Checking an installer's signature needs Windows.", updates.Availability.Reason);
        using var unsigned = Updates(Channel(requireSignature: false)); // a NOT-SHIPPABLE test build does not ask
        Assert.True(unsigned.Availability.Supported);
    }

    [Fact]
    public async Task A_newer_build_downloads_verifies_and_installs_only_when_the_app_quits()
    {
        Publish(build: 4);
        var updates = Updates(Channel());
        var seen = await Cycle(updates);

        Assert.Equal([UpdateStatusKind.Found, UpdateStatusKind.Downloaded, UpdateStatusKind.Finished], seen.Select(s => s.Kind));
        Assert.Equal("1.1.1", seen[0].Version);
        string pending = Assert.IsType<string>(updates.PendingInstaller);
        Assert.Equal(_msi, File.ReadAllBytes(pending));
        Assert.Equal((pending, Publisher), Assert.Single(_trust.Checked));
        Assert.Empty(_launcher.Started); // nothing runs during the session

        updates.Dispose();
        var (path, log) = Assert.Single(_launcher.Started);
        Assert.Equal(pending, path);
        Assert.EndsWith("install-4.log", log, StringComparison.Ordinal);
        updates.Dispose(); // once only
        Assert.Single(_launcher.Started);
    }

    [Fact]
    public async Task The_same_or_an_older_build_is_up_to_date_and_nothing_is_downloaded()
    {
        Publish(build: 3, version: "1.1.0");
        using var updates = Updates(Channel(build: 3));
        var seen = await Cycle(updates);
        Assert.Equal([UpdateStatusKind.UpToDate, UpdateStatusKind.Finished], seen.Select(s => s.Kind));
        Assert.Null(seen[0].Message);
        Assert.DoesNotContain(_server.Requests, r => r.EndsWith(".msi", StringComparison.Ordinal));
        Assert.Null(await updates.CheckAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_release_for_a_newer_os_is_not_offered_and_says_so()
    {
        Publish(build: 4, minimumOs: "10.0.26100");
        using var updates = Updates(Channel(), new FeedUpdatesOptions { FirstCheckDelay = TimeSpan.FromHours(1), OsVersion = new Version(10, 0, 19045) });
        var seen = await Cycle(updates);
        Assert.Equal(UpdateStatusKind.UpToDate, seen[0].Kind);
        Assert.Contains("10.0.26100", seen[0].Message, StringComparison.Ordinal);
        Assert.Null(updates.PendingInstaller);
    }

    [Fact]
    public async Task A_download_that_does_not_match_the_feed_is_deleted_and_never_installed()
    {
        Publish(build: 4, sha: new string('0', 64));
        using var updates = Updates(Channel());
        var seen = await Cycle(updates);
        var failed = Assert.Single(seen, s => s.Kind == UpdateStatusKind.Failed);
        Assert.Contains("SHA-256", failed.Message, StringComparison.Ordinal);
        Assert.Null(updates.PendingInstaller);
        Assert.Empty(Directory.EnumerateFiles(updates.Folder, "*.msi*"));
        Assert.Empty(_trust.Checked); // never got as far as the signature
    }

    [Fact]
    public async Task An_installer_whose_signature_fails_is_deleted_and_never_installed()
    {
        Publish(build: 4);
        _trust.Answer = "The update is signed by \"Someone Else\", not by \"Interapp Development, Inc.\".";
        var updates = Updates(Channel());
        var seen = await Cycle(updates);
        var failed = Assert.Single(seen, s => s.Kind == UpdateStatusKind.Failed);
        Assert.StartsWith("The update is signed by \"Someone Else\"", failed.Message, StringComparison.Ordinal);
        Assert.Null(updates.PendingInstaller);
        Assert.Empty(Directory.EnumerateFiles(updates.Folder, "*.msi"));
        updates.Dispose();
        Assert.Empty(_launcher.Started);
    }

    [Fact]
    public async Task An_unsigned_test_channel_skips_the_signature_but_not_the_hash()
    {
        Publish(build: 4);
        using var updates = Updates(Channel(requireSignature: false));
        var seen = await Cycle(updates);
        Assert.Contains(seen, s => s.Kind == UpdateStatusKind.Downloaded);
        Assert.Empty(_trust.Checked);
    }

    [Fact]
    public async Task A_feed_that_cannot_be_read_fails_with_a_sentence()
    {
        _server.Files["latest-win-x64.json"] = Encoding.UTF8.GetBytes("{\"format\":2}");
        using var updates = Updates(Channel());
        var seen = await Cycle(updates);
        Assert.Equal([UpdateStatusKind.Failed, UpdateStatusKind.Finished], seen.Select(s => s.Kind));
        Assert.Contains("format 2", seen[0].Message, StringComparison.Ordinal);

        _server.Files.Clear(); // 404
        await Assert.ThrowsAsync<InvalidOperationException>(() => updates.CheckAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_complete_earlier_download_is_reused_and_old_ones_are_cleared_at_start()
    {
        Publish(build: 4);
        using (var first = Updates(Channel()))
            await Cycle(first);
        int msiRequests = _server.Requests.Count(r => r.EndsWith(".msi", StringComparison.Ordinal));

        using (var again = Updates(Channel()))
        {
            await Cycle(again);
            Assert.NotNull(again.PendingInstaller);
        }
        Assert.Equal(msiRequests, _server.Requests.Count(r => r.EndsWith(".msi", StringComparison.Ordinal)));

        // After the update, build 4 starts and clears its own installer and log.
        string folder = Path.Combine(_paths.DataRoot, FeedUpdates.FolderName);
        File.WriteAllText(Path.Combine(folder, "install-4.log"), "log");
        using var updated = Updates(Channel(build: 4));
        updated.StartWithUi();
        Assert.Empty(Directory.EnumerateFiles(folder, "update-*"));
        Assert.Empty(Directory.EnumerateFiles(folder, "install-*"));
    }

    [Fact]
    public async Task Automatic_checks_default_on_survive_a_restart_and_run_after_the_first_delay()
    {
        using (var updates = Updates(Channel()))
        {
            Assert.True(updates.AutomaticChecks);
            Assert.True(updates.AutomaticDownloads); // an update always downloads by itself here
            updates.AutomaticChecks = false;
            Assert.False(updates.AutomaticDownloads);
        }
        using (var restarted = Updates(Channel()))
        {
            Assert.False(restarted.AutomaticChecks);
            restarted.AutomaticChecks = true;
        }

        Publish(build: 4);
        using var scheduled = Updates(Channel(), new FeedUpdatesOptions { FirstCheckDelay = TimeSpan.FromMilliseconds(50) });
        var downloaded = new TaskCompletionSource();
        scheduled.StatusChanged += (_, s) => { if (s.Kind == UpdateStatusKind.Downloaded) downloaded.TrySetResult(); };
        scheduled.StartWithUi();
        await downloaded.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        Assert.NotNull(scheduled.PendingInstaller);
    }

    private sealed class FakeTrust : IInstallerTrust
    {
        public Capability Availability { get; set; } = Capability.Yes;
        public string? Answer { get; set; }
        public ConcurrentQueue<(string Path, string Publisher)> Checked { get; } = new();

        public string? Check(string installerPath, string publisher)
        {
            Checked.Enqueue((installerPath, publisher));
            return Answer;
        }
    }

    private sealed class FakeLauncher : IInstallerLauncher
    {
        public Capability Availability => Capability.Yes;
        public string Extension => ".msi";
        public List<(string Path, string Log)> Started { get; } = new();
        public void InstallAfterExit(string installerPath, string logPath) => Started.Add((installerPath, logPath));
    }

    /// <summary>A loopback host for the feed and the installer: path to bytes, 404 for anything else.</summary>
    private sealed class FeedServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly Task _loop;

        public FeedServer()
        {
            int port;
            using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                port = ((IPEndPoint)probe.LocalEndpoint).Port;
            }
            Prefix = $"http://127.0.0.1:{port}/";
            _listener.Prefixes.Add(Prefix);
            _listener.Start();
            _loop = Task.Run(Serve);
        }

        public string Prefix { get; }
        public ConcurrentDictionary<string, byte[]> Files { get; } = new();
        public ConcurrentQueue<string> Requests { get; } = new();

        private async Task Serve()
        {
            while (true)
            {
                HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync().ConfigureAwait(false); }
                catch { return; }
                try
                {
                    string path = ctx.Request.Url!.AbsolutePath.TrimStart('/');
                    Requests.Enqueue(path);
                    if (Files.TryGetValue(path, out var body))
                    {
                        ctx.Response.StatusCode = 200;
                        ctx.Response.ContentLength64 = body.Length;
                        ctx.Response.OutputStream.Write(body);
                    }
                    else ctx.Response.StatusCode = 404;
                    ctx.Response.Close();
                }
                catch { /* the client went away */ }
            }
        }

        public void Dispose()
        {
            _listener.Close();
            try { _loop.Wait(TimeSpan.FromSeconds(2)); } catch { }
        }
    }
}
