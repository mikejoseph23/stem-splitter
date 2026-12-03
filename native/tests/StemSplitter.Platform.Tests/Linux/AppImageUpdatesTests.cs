using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Updates;
using StemSplitter.Platform.Linux.Updates;

namespace StemSplitter.Platform.Tests.Linux;

/// <summary>
/// The AppImage's updater (L2): the Ed25519 trust, the in-place replacement, the desktop entry, and an N to N+1 update
/// through the real <see cref="FeedUpdates"/> with a loopback feed. Everything here runs on the Mac too (the replacement
/// and file modes are plain Unix); Windows skips the file-mode tests.
/// </summary>
public class AppImageUpdatesTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("stem-appimage").FullName;

    public void Dispose()
    {
        foreach (var dir in Directory.EnumerateDirectories(_temp, "*", SearchOption.AllDirectories))
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.Delete(_temp, recursive: true);
    }

    private static UpdateFeedItem Item(string? signature) =>
        new("1.1.1", 4, new Uri("https://example.invalid/a.AppImage"), new string('0', 64), 1, null, null) { Signature = signature };

    private string Signed(byte[] body, out string signature)
    {
        string path = Path.Combine(_temp, $"file-{Guid.NewGuid():N}");
        File.WriteAllBytes(path, body);
        signature = Convert.ToBase64String(Ed25519.Sign(Ed25519Tests.SparkleSeed, body));
        return path;
    }

    [Fact]
    public void The_trust_accepts_only_a_feed_signature_that_verifies_under_the_pinned_key()
    {
        var trust = new Ed25519Trust();
        Assert.True(trust.Availability.Supported);
        string file = Signed(Encoding.UTF8.GetBytes("an AppImage"), out string signature);
        string key = Ed25519Tests.SparklePublicKey;

        Assert.Null(trust.Check(file, key, Item(signature)));
        Assert.Equal(Ed25519Trust.NoSignatureReason, trust.Check(file, key, Item(null)));
        Assert.Equal(Ed25519Trust.NoSignatureReason, trust.Check(file, key)); // the feed's entry is needed
        File.AppendAllText(file, "!");
        Assert.Equal(Ed25519Trust.BadSignatureReason, trust.Check(file, key, Item(signature)));
        Assert.Equal("The update feed's signature is not a base64 Ed25519 signature.", trust.Check(file, key, Item("not base64!")));
        Assert.Equal("This build's update key is not a base64 Ed25519 public key, so no update can be trusted.", trust.Check(file, "AAAA", Item(signature)));
    }

    [Fact]
    public void Replacing_keeps_the_old_files_permissions_and_leaves_no_copy_behind()
    {
        if (OperatingSystem.IsWindows()) return;
        string target = Path.Combine(_temp, "StemSplitter-1.1.0-x86_64.AppImage");
        File.WriteAllText(target, "old");
        var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute;
        File.SetUnixFileMode(target, mode);
        string update = Path.Combine(_temp, "update-4.AppImage");
        File.WriteAllText(update, "the new version");
        File.SetUnixFileMode(update, UnixFileMode.UserRead | UnixFileMode.UserWrite);

        var installer = new AppImageInstaller(new AppImageEnvironment(target, _temp, _temp));
        Assert.True(installer.Availability.Supported);
        string log = Path.Combine(_temp, "install-4.log");
        installer.InstallAfterExit(update, log);

        Assert.Equal("the new version", File.ReadAllText(target));
        Assert.Equal(mode, File.GetUnixFileMode(target));
        Assert.Equal(["StemSplitter-1.1.0-x86_64.AppImage", "install-4.log", "update-4.AppImage"],
            Directory.EnumerateFileSystemEntries(_temp).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.EndsWith("replaced", File.ReadAllLines(log)[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void A_linked_appimage_has_its_file_replaced_and_the_link_kept()
    {
        if (OperatingSystem.IsWindows()) return;
        string real = Path.Combine(_temp, "real.AppImage");
        File.WriteAllText(real, "old");
        string link = Path.Combine(_temp, "StemSplitter.AppImage");
        File.CreateSymbolicLink(link, real);
        string update = Path.Combine(_temp, "u");
        File.WriteAllText(update, "new");

        var installer = new AppImageInstaller(new AppImageEnvironment(link, _temp, _temp));
        Assert.Equal(Path.GetFullPath(real), installer.Target);
        installer.InstallAfterExit(update, Path.Combine(_temp, "log"));
        Assert.Equal("new", File.ReadAllText(real));
        Assert.NotNull(new FileInfo(link).LinkTarget);
    }

    [Fact]
    public void Without_an_appimage_or_in_a_folder_it_cannot_change_the_installer_says_why()
    {
        if (OperatingSystem.IsWindows()) return;
        Assert.Equal(AppImageInstaller.NotAnAppImageReason, new AppImageInstaller(new AppImageEnvironment(null, _temp, _temp)).Availability.Reason);
        Assert.Equal(AppImageInstaller.NotAnAppImageReason,
            new AppImageInstaller(new AppImageEnvironment(Path.Combine(_temp, "gone.AppImage"), _temp, _temp)).Availability.Reason);

        if (Environment.UserName == "root") return; // root writes anywhere
        string locked = Path.Combine(_temp, "opt");
        Directory.CreateDirectory(locked);
        string target = Path.Combine(locked, "StemSplitter.AppImage");
        File.WriteAllText(target, "old");
        File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var installer = new AppImageInstaller(new AppImageEnvironment(target, _temp, _temp));
        Assert.Equal(AppImageInstaller.ReadOnlyReason(locked), installer.Availability.Reason);
        Assert.StartsWith("The AppImage is in a folder you cannot change (", installer.Availability.Reason, StringComparison.Ordinal);

        string update = Path.Combine(_temp, "u");
        File.WriteAllText(update, "new");
        var ex = Assert.Throws<IOException>(() => AppImageInstaller.Replace(update, target));
        Assert.StartsWith("The AppImage could not be replaced with the update (", ex.Message, StringComparison.Ordinal);
        Assert.Equal("old", File.ReadAllText(target));
    }

    [Fact]
    public void The_desktop_entry_points_at_the_appimage_and_is_rewritten_only_when_it_moves()
    {
        if (OperatingSystem.IsWindows()) return; // the expected text uses Unix paths
        string program = Path.Combine(_temp, "mount", "usr", "bin");
        string icons = Path.Combine(_temp, "mount", "usr", "share", "icons", "hicolor", "256x256", "apps");
        Directory.CreateDirectory(program);
        Directory.CreateDirectory(icons);
        File.WriteAllBytes(Path.Combine(icons, AppImageDesktopEntry.AppId + ".png"), [1, 2, 3]);
        string data = Path.Combine(_temp, "xdg");
        string appImage = Path.Combine(_temp, "My Apps", "Stem Splitter $1.AppImage");

        var entry = new AppImageDesktopEntry(new AppImageEnvironment(appImage, data, program));
        Assert.True(entry.Write());
        string text = File.ReadAllText(Path.Combine(data, "applications", "net.iadev.stem-splitter.desktop"));
        Assert.Contains("Exec=\"" + _temp + "/My Apps/Stem Splitter \\\\$1.AppImage\"\n", text, StringComparison.Ordinal);
        Assert.Contains("Icon=net.iadev.stem-splitter\n", text, StringComparison.Ordinal);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(data, "icons", "hicolor", "256x256", "apps", "net.iadev.stem-splitter.png")));
        Assert.False(entry.Write()); // nothing changed

        var moved = new AppImageDesktopEntry(new AppImageEnvironment(Path.Combine(_temp, "Other.AppImage"), data, program));
        Assert.True(moved.Write());
        Assert.Contains("Exec=\"" + Path.Combine(_temp, "Other.AppImage") + "\"", File.ReadAllText(moved.EntryPath), StringComparison.Ordinal);

        Assert.False(new AppImageDesktopEntry(new AppImageEnvironment(null, Path.Combine(_temp, "x"), program)).Write());
        Assert.False(new AppImageDesktopEntry(new AppImageEnvironment(appImage, Path.Combine(_temp, "y"), program, SkipDesktopEntry: true)).Write());
        Assert.False(Directory.Exists(Path.Combine(_temp, "x")) || Directory.Exists(Path.Combine(_temp, "y")));
    }

    [Fact]
    public void Exec_quotes_the_path_as_the_desktop_entry_spec_asks()
    {
        Assert.Equal("\"/home/a/b.AppImage\"", AppImageDesktopEntry.ExecValue("/home/a/b.AppImage"));
        Assert.Equal("\"/home/a b/100%%.AppImage\"", AppImageDesktopEntry.ExecValue("/home/a b/100%.AppImage"));
        // Inside the quotes " ` $ \ take a backslash; then every backslash in a desktop file value is doubled.
        Assert.Equal("\"/x/\\\\\"q\\\\`\\\\$\\\\\\\\.AppImage\"", AppImageDesktopEntry.ExecValue("/x/\"q`$\\.AppImage"));
    }

    [Fact]
    public void The_environment_reads_appimage_xdg_data_home_and_the_opt_out()
    {
        var vars = new Dictionary<string, string> { ["APPIMAGE"] = "/a/S.AppImage", ["XDG_DATA_HOME"] = "/d", ["STEM_NO_DESKTOP_ENTRY"] = "1" };
        var env = AppImageEnvironment.From(n => vars.GetValueOrDefault(n), "/home/u", "/p");
        Assert.Equal(new AppImageEnvironment("/a/S.AppImage", "/d", "/p", SkipDesktopEntry: true), env);
        var bare = AppImageEnvironment.From(_ => null, "/home/u", "/p");
        Assert.Null(bare.AppImagePath);
        Assert.Equal(Path.Combine("/home/u", ".local", "share"), bare.DataHome);
        Assert.False(bare.SkipDesktopEntry);
    }

    [Fact]
    public async Task An_appimage_updates_from_n_to_n_plus_1_through_a_signed_feed_when_the_app_quits()
    {
        if (OperatingSystem.IsWindows()) return;
        // Build N is the running AppImage; build N+1 is on a loopback feed, signed with a throwaway key.
        string apps = Path.Combine(_temp, "Applications");
        Directory.CreateDirectory(apps);
        string running = Path.Combine(apps, "StemSplitter-1.1.0-x86_64.AppImage");
        File.WriteAllBytes(running, Encoding.UTF8.GetBytes("build 3"));
        File.SetUnixFileMode(running, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        byte[] next = RandomNumberGenerator.GetBytes(150_000);

        using var server = new LoopbackServer();
        string Feed(byte[] body, string signature) =>
            $"{{\"format\":1,\"version\":\"1.1.1\",\"build\":4,\"url\":\"{server.Prefix}StemSplitter-1.1.1-x86_64.AppImage\"," +
            $"\"sha256\":\"{Convert.ToHexStringLower(SHA256.HashData(body))}\",\"size\":{body.Length},\"edSignature\":\"{signature}\"}}";
        server.Files["StemSplitter-1.1.1-x86_64.AppImage"] = next;

        var paths = new AppPaths(new AppPathsEnvironment(PlatformKind.Linux, _temp, n => n == "STEM_DATA_DIR" ? Path.Combine(_temp, "data") : null, "1000"));
        var channel = new UpdateChannel(new Uri(server.Prefix + "latest-linux-x64.json"), "1.1.0", 3, Ed25519Tests.SparklePublicKey, RequireSignature: true);
        var installer = new AppImageInstaller(new AppImageEnvironment(running, _temp, _temp));

        // A feed signed by someone else: downloaded, refused, deleted, nothing installed.
        byte[] stranger = Enumerable.Repeat((byte)7, 32).ToArray();
        server.Files["latest-linux-x64.json"] = Encoding.UTF8.GetBytes(Feed(next, Convert.ToBase64String(Ed25519.Sign(stranger, next))));
        using (var refused = new FeedUpdates(channel, paths, new Ed25519Trust(), installer, options: new FeedUpdatesOptions { FirstCheckDelay = TimeSpan.FromHours(1) }))
        {
            var seen = await Cycle(refused);
            Assert.Equal(UpdateStatusKind.Failed, seen[^2].Kind);
            Assert.Equal(Ed25519Trust.BadSignatureReason + " The download was deleted.", seen[^2].Message);
            Assert.Null(refused.PendingInstaller);
        }
        Assert.Equal("build 3", File.ReadAllText(running));

        // The real signature: downloaded, verified, and installed over the running file when the app quits.
        server.Files["latest-linux-x64.json"] = Encoding.UTF8.GetBytes(Feed(next, Convert.ToBase64String(Ed25519.Sign(Ed25519Tests.SparkleSeed, next))));
        var updates = new FeedUpdates(channel, paths, new Ed25519Trust(), installer, options: new FeedUpdatesOptions { FirstCheckDelay = TimeSpan.FromHours(1) });
        var kinds = (await Cycle(updates)).Select(s => s.Kind).ToList();
        Assert.Equal([UpdateStatusKind.Found, UpdateStatusKind.Downloaded, UpdateStatusKind.Finished], kinds);
        Assert.Equal("build 3", File.ReadAllText(running)); // nothing changes during the session
        updates.Dispose();
        Assert.Equal(next, File.ReadAllBytes(running));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(running));
        Assert.Equal(["StemSplitter-1.1.0-x86_64.AppImage"], Directory.EnumerateFileSystemEntries(apps).Select(Path.GetFileName));
    }

    private static async Task<List<UpdateStatus>> Cycle(FeedUpdates updates)
    {
        var seen = new ConcurrentQueue<UpdateStatus>();
        updates.StatusChanged += (_, s) => seen.Enqueue(s);
        updates.StartWithUi();
        Assert.True(updates.Availability.Supported, updates.Availability.Reason);
        updates.CheckInteractively();
        await updates.StartCycle().WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        return seen.ToList();
    }

    /// <summary>A loopback host for the feed and the AppImage: path to bytes, 404 for anything else.</summary>
    private sealed class LoopbackServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly Task _loop;

        public LoopbackServer()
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

        private async Task Serve()
        {
            while (true)
            {
                HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync().ConfigureAwait(false); }
                catch { return; }
                try
                {
                    if (Files.TryGetValue(ctx.Request.Url!.AbsolutePath.TrimStart('/'), out var body))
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
            try { _loop.Wait(TimeSpan.FromSeconds(2)); } catch { /* closed */ }
        }
    }
}
