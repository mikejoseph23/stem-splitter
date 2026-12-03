using StemSplitter.Core.Platform;
using StemSplitter.Platform.Mac.Updates;
using Kind = StemSplitter.Platform.Mac.Updates.StemUpdaterNative.EventKind;

namespace StemSplitter.Platform.Tests;

/// <summary>
/// <see cref="MacSparkleUpdates"/> over a fake shim: what makes it available, how it starts, and how Sparkle's events
/// become statuses and quiet-check answers. The real shim's load check is <see cref="StemUpdaterLibraryTests"/>.
/// </summary>
public sealed class MacSparkleUpdatesTests
{
    private sealed class FakeShim : ISparkleShim
    {
        public Capability ProbeResult { get; set; } = Capability.Yes;
        public int Probes { get; private set; }
        public int Starts { get; private set; }
        public StemUpdaterNative.StartFlags? StartedWith { get; private set; }
        public Action<Kind, string?>? OnEvent { get; private set; }
        /// <summary>Sparkle refusing to start: sent as an event during ssu_start, as the real shim does on the main thread.</summary>
        public string? FailStartWith { get; set; }
        public int UserChecks { get; private set; }
        public int QuietChecks { get; private set; }
        public int SettingWrites { get; private set; }
        private bool _checks = true;

        public Capability Probe() { Probes++; return ProbeResult; }

        public int Start(StemUpdaterNative.StartFlags flags, Action<Kind, string?> onEvent, out string error)
        {
            Starts++;
            StartedWith = flags;
            OnEvent = onEvent;
            error = string.Empty;
            if (FailStartWith is { } failure) onEvent(Kind.Aborted, failure);
            return 0;
        }

        public int CheckForUpdates() { UserChecks++; return 0; }
        public int ProbeForUpdate() { QuietChecks++; return 0; }
        public bool CanCheck { get; set; } = true;
        public bool AutomaticChecks
        {
            get => _checks;
            set { SettingWrites++; _checks = value; }
        }
        public bool AutomaticDownloads { get; set; }

        public void Send(Kind kind, string? text = null) => OnEvent!(kind, text);
    }

    private static readonly Dictionary<string, string> ReleasePlist = new()
    {
        ["SUFeedURL"] = "https://www.iadev.net/stem-splitter/appcast-osx-arm64.xml",
        ["SUPublicEDKey"] = "kq7x0yR0bP6l8KQ2y0dXv9bJmF0b0uS1o5m4y7g6b5Q=",
    };

    private static (MacSparkleUpdates, FakeShim) Make(IReadOnlyDictionary<string, string>? plist = null)
    {
        var shim = new FakeShim();
        return (new MacSparkleUpdates(plist ?? ReleasePlist, shim), shim);
    }

    private static void MacOnly()
    {
        if (!OperatingSystem.IsMacOS()) Assert.Skip("MacSparkleUpdates reports macOS-only first elsewhere");
    }

    [Fact]
    public void A_dev_build_has_no_feed_says_so_and_never_loads_the_library()
    {
        MacOnly();
        var (updates, shim) = Make(new Dictionary<string, string> { ["CFBundleIdentifier"] = "net.iadev.stem-splitter.dev" });

        Assert.Equal(Capability.No(MacSparkleUpdates.NoFeedReason), updates.Availability);
        Assert.Equal("This build has no update feed.", updates.Availability.Reason);
        updates.StartWithUi();
        updates.AutomaticChecks = false;
        Assert.False(updates.AutomaticChecks);
        Assert.False(updates.CanCheckInteractively);
        Assert.Equal(0, shim.Probes);
        Assert.Equal(0, shim.Starts);
        Assert.Equal(0, shim.SettingWrites);
        Assert.Throws<InvalidOperationException>(updates.CheckInteractively);
    }

    [Theory]
    [InlineData("http://www.iadev.net/stem-splitter/appcast-osx-arm64.xml", false)]
    [InlineData("not a url", false)]
    [InlineData("http://127.0.0.1:8765/appcast.xml", true)]
    [InlineData("http://localhost:8765/appcast.xml", true)]
    public void A_feed_must_be_https_unless_it_is_a_local_test_feed(string feed, bool ok)
    {
        MacOnly();
        var (updates, _) = Make(new Dictionary<string, string>(ReleasePlist) { ["SUFeedURL"] = feed });
        Assert.Equal(ok, updates.Availability.Supported);
        if (!ok) Assert.Equal(MacSparkleUpdates.InsecureFeedReason, updates.Availability.Reason);
    }

    [Fact]
    public void A_feed_without_the_signing_key_is_not_used()
    {
        MacOnly();
        var (updates, _) = Make(new Dictionary<string, string> { ["SUFeedURL"] = ReleasePlist["SUFeedURL"] });
        Assert.Equal(MacSparkleUpdates.NoKeyReason, updates.Availability.Reason);
    }

    [Fact]
    public void A_missing_library_is_reported_with_the_shims_reason()
    {
        MacOnly();
        var (updates, shim) = Make();
        shim.ProbeResult = Capability.No(StemUpdaterNative.NotBuiltReason);
        Assert.Equal(StemUpdaterNative.NotBuiltReason, updates.Availability.Reason);
        updates.StartWithUi();
        Assert.Equal(0, shim.Starts);
    }

    [Fact]
    public void A_release_build_starts_once_without_the_install_immediately_flag()
    {
        MacOnly();
        var (updates, shim) = Make();
        Assert.True(updates.Availability.Supported);

        updates.StartWithUi();
        updates.StartWithUi();

        Assert.Equal(1, shim.Starts);
        Assert.Equal(StemUpdaterNative.StartFlags.None, shim.StartedWith); // an update installs on quit, never mid-session
        Assert.True(updates.CanCheckInteractively);
        updates.CheckInteractively();
        Assert.Equal(1, shim.UserChecks);
    }

    [Fact]
    public void Before_the_start_nothing_can_be_checked()
    {
        MacOnly();
        var (updates, shim) = Make();
        Assert.False(updates.CanCheckInteractively);
        Assert.Throws<InvalidOperationException>(updates.CheckInteractively);
        Assert.Equal(0, shim.UserChecks);
    }

    [Fact]
    public void Sparkle_refusing_to_start_makes_updates_unavailable_with_its_sentence()
    {
        MacOnly();
        var (updates, shim) = Make();
        var seen = new List<UpdateStatus>();
        updates.StatusChanged += (_, s) => seen.Add(s);
        shim.FailStartWith = "Sparkle could not start: The provided EdDSA key could not be decoded.";

        updates.StartWithUi();

        Assert.False(updates.Availability.Supported);
        Assert.Equal(shim.FailStartWith, updates.Availability.Reason);
        Assert.False(updates.CanCheckInteractively);
        Assert.Equal(UpdateStatusKind.Failed, Assert.Single(seen).Kind);
    }

    [Fact]
    public void The_setting_reads_and_writes_through_to_sparkle()
    {
        MacOnly();
        var (updates, shim) = Make();
        updates.StartWithUi();
        Assert.True(updates.AutomaticChecks);
        updates.AutomaticChecks = false;
        Assert.False(shim.AutomaticChecks);
        shim.AutomaticDownloads = true;
        Assert.True(updates.AutomaticDownloads);
    }

    [Fact]
    public void Sparkles_events_become_statuses_and_no_update_is_not_reported_as_a_failure()
    {
        MacOnly();
        var (updates, shim) = Make();
        var seen = new List<UpdateStatus>();
        updates.StatusChanged += (_, s) => seen.Add(s);
        updates.StartWithUi();

        shim.Send(Kind.FoundUpdate, "1.1.0");
        shim.Send(Kind.Downloaded, "1.1.0");
        shim.Send(Kind.WillInstall, "1.1.0");
        shim.Send(Kind.WillRelaunch);
        shim.Send(Kind.FinishedCycle);
        // Sparkle reports "no update" three times: not found, an abort with SUNoUpdateError, and the cycle's error.
        shim.Send(Kind.NoUpdate, "You're up to date!");
        shim.Send(Kind.Aborted, "You're up to date!");
        shim.Send(Kind.FinishedCycle, "You're up to date!");
        shim.Send(Kind.Aborted, "The update is improperly signed.");

        Assert.Equal(
            new[]
            {
                new UpdateStatus(UpdateStatusKind.Found, "1.1.0"),
                new UpdateStatus(UpdateStatusKind.Downloaded, "1.1.0"),
                new UpdateStatus(UpdateStatusKind.WillInstall, "1.1.0"),
                new UpdateStatus(UpdateStatusKind.WillRelaunch),
                new UpdateStatus(UpdateStatusKind.Finished),
                new UpdateStatus(UpdateStatusKind.UpToDate, Message: "You're up to date!"),
                new UpdateStatus(UpdateStatusKind.Finished),
                new UpdateStatus(UpdateStatusKind.Failed, Message: "The update is improperly signed."),
            },
            seen);
        Assert.True(updates.Availability.Supported);
    }

    [Fact]
    public async Task A_quiet_check_answers_from_the_next_found_or_none()
    {
        MacOnly();
        var (updates, shim) = Make();
        updates.StartWithUi();

        var found = updates.CheckAsync(TestContext.Current.CancellationToken);
        var same = updates.CheckAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, shim.QuietChecks); // one probe at a time
        shim.Send(Kind.FoundUpdate, "1.1.0");
        Assert.Equal("1.1.0", (await found)!.Version);
        Assert.Equal("1.1.0", (await same)!.Version);

        var none = updates.CheckAsync(TestContext.Current.CancellationToken);
        shim.Send(Kind.NoUpdate, "You're up to date!");
        Assert.Null(await none);
        shim.Send(Kind.FinishedCycle, "You're up to date!"); // the end of that cycle

        var failed = updates.CheckAsync(TestContext.Current.CancellationToken);
        shim.Send(Kind.FinishedCycle, "The appcast could not be read.");
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => failed);
        Assert.Equal("The appcast could not be read.", ex.Message);
    }

    [Fact]
    public async Task A_quiet_check_on_a_build_without_updates_answers_null_at_once()
    {
        MacOnly();
        var (updates, shim) = Make(new Dictionary<string, string>());
        Assert.Null(await updates.CheckAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, shim.QuietChecks);
    }
}

/// <summary>Reading the bundle's Info.plist, as <c>make-app.sh</c> writes it.</summary>
public sealed class MacBundleInfoTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("stem-plist").FullName;

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    private string Bundle(string plist)
    {
        string macOs = Path.Combine(_temp, "Stem Splitter.app", "Contents", "MacOS");
        Directory.CreateDirectory(macOs);
        File.WriteAllText(Path.Combine(_temp, "Stem Splitter.app", "Contents", "Info.plist"), plist);
        return macOs;
    }

    [Fact]
    public void Reads_the_string_bool_and_number_values_of_the_bundles_info_plist_without_fetching_its_dtd()
    {
        string macOs = Bundle("""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
              <key>CFBundleIdentifier</key><string>net.iadev.stem-splitter</string>
              <key>SUFeedURL</key><string>https://www.iadev.net/stem-splitter/appcast-osx-arm64.xml</string>
              <key>SUEnableAutomaticChecks</key><true/>
              <key>SUScheduledCheckInterval</key><integer>86400</integer>
              <key>SomeArray</key><array><string>x</string></array>
              <key>After</key><string>still read</string>
            </dict>
            </plist>
            """);

        var info = MacBundleInfo.FromProgramFolder(macOs + Path.DirectorySeparatorChar);

        Assert.Equal("net.iadev.stem-splitter", info["CFBundleIdentifier"]);
        Assert.Equal("https://www.iadev.net/stem-splitter/appcast-osx-arm64.xml", info["SUFeedURL"]);
        Assert.Equal("true", info["SUEnableAutomaticChecks"]);
        Assert.Equal("86400", info["SUScheduledCheckInterval"]);
        Assert.False(info.ContainsKey("SomeArray"));
        Assert.Equal("still read", info["After"]);
    }

    [Fact]
    public void Outside_a_bundle_or_with_a_broken_file_there_is_nothing()
    {
        Assert.Empty(MacBundleInfo.FromProgramFolder(_temp));
        Assert.Empty(MacBundleInfo.FromProgramFolder(Bundle("<plist><dict><key>Oops")));
    }
}
