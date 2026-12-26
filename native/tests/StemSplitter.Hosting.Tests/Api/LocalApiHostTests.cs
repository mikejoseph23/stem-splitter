#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Engine;
using StemSplitter.Core.Library;
using StemSplitter.Core.LocalApi;
using StemSplitter.Core.Platform;
using StemSplitter.Platform;
using StemSplitter.Platform.Mac.Api;

namespace StemSplitter.Hosting.Tests.Api;

/// <summary>When the app starts and stops the local API, and where it is off.</summary>
public sealed class LocalApiHostTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("stem-apihost").FullName;

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    private sealed class ScriptedTransport(Func<ILocalApiListener> listen) : ILocalApiTransport
    {
        public Capability Availability => Capability.Yes;
        public ILocalApiListener Listen(string version) => listen();
    }

    private sealed class SilentListener : ILocalApiListener
    {
        public bool Closed { get; private set; }
        public async Task<ILocalApiConnection> AcceptAsync(CancellationToken ct) { await Task.Delay(Timeout.Infinite, ct); throw new InvalidOperationException(); }
        public void Dispose() => Closed = true;
    }

    private AppHost App(Func<ILocalApiListener> listen) => AppHost.Create(HostOptions.ForTests(_temp) with { LocalApiTransport = new ScriptedTransport(listen) });

    [Fact]
    public async Task It_listens_before_the_model_loads_and_stops_with_the_app()
    {
        var listener = new SilentListener();
        AppHost? app = null;
        bool? startedAlready = null;
        app = App(() => { startedAlready = app!.IsRunning; return listener; });
        await app.StartWithControlAsync();
        Assert.False(startedAlready);
        Assert.True(app.IsRunning);
        Assert.True(app.Api.Status.Supported);
        Assert.False(listener.Closed);
        await app.StopAsync();
        Assert.True(listener.Closed);
        await app.DisposeAsync();
    }

    [Fact]
    public async Task A_failure_to_listen_never_stops_the_app()
    {
        await using var app = App(() => throw new UnauthorizedAccessException("no"));
        await app.StartWithControlAsync();
        Assert.True(app.IsRunning);
        Assert.False(app.Api.Status.Supported);
        Assert.NotEmpty(app.Api.Status.Reason!);
    }

    [Fact]
    public async Task A_second_copy_never_listens()
    {
        bool listened = false;
        await using var first = App(() => new SilentListener());
        await first.StartWithControlAsync();
        await using var second = App(() => { listened = true; return new SilentListener(); });
        await Assert.ThrowsAsync<StemSplitter.Hosting.Control.ControlEndpointException>(() => second.StartWithControlAsync());
        Assert.False(listened);
    }

    [Fact]
    public async Task Hosts_without_a_window_have_none()
    {
        await using var app = AppHost.Create(HostOptions.ForTests(_temp));
        await app.StartWithControlAsync();
        Assert.False(app.Api.Status.Supported);
        Assert.False(HostOptions.Production.LocalApi);
        Assert.True(HostOptions.App.LocalApi);
    }

    [Fact]
    public async Task Until_the_question_has_a_window_the_app_says_no()
    {
        await using var app = AppHost.Create(HostOptions.ForTests(_temp));
        Assert.Equal(ApprovalState.Denied, await app.Host.Get<ApprovalDesk>().AskAsync(ApiRig.Pmo, CancellationToken.None));
    }

    [Theory]
    [InlineData(PlatformKind.Linux, null)]
    [InlineData(PlatformKind.Linux, "/tmp/x")]
    [InlineData(PlatformKind.MacOS, "/tmp/x")]
    [InlineData(PlatformKind.Windows, @"C:\x")]
    public async Task Linux_and_a_plain_folder_of_songs_have_no_local_api_and_say_so(PlatformKind os, string? cacheDir)
    {
        var plain = HostOptions.ForTests(_temp) with { Platform = os, LibraryRoot = cacheDir ?? Path.Combine(_temp, "library") };
        await using var app = AppHost.Create(plain);
        var env = new AppPathsEnvironment(os, _temp, n => n == "STEM_CACHE_DIR" ? cacheDir : null, "1");
        var transport = StemSplitterHost.Transport(app.Host.Services, true, os, env);
        Assert.False(transport.Availability.Supported);
        Assert.Contains(os == PlatformKind.Linux ? "Linux" : "shared song library", transport.Availability.Reason);
    }

    [Fact]
    public async Task A_Mac_listens_in_the_shared_library()
    {
        if (!OperatingSystem.IsMacOS()) return;
        string library = Path.Combine(_temp, "songs");
        await using var app = AppHost.Create(HostOptions.ForTests(_temp) with { LibraryRoot = null, SharedLibraryRoot = library });
        var env = new AppPathsEnvironment(PlatformKind.MacOS, _temp, n => n == "STEM_LIBRARY_DIR" ? library : null, "501");
        var transport = StemSplitterHost.Transport(app.Host.Services, true, PlatformKind.MacOS, env);
        Assert.IsType<LoopbackTransport>(transport);
        using (transport.Listen("2.2.0")) Assert.True(File.Exists(Path.Combine(library, ".api", "endpoint.json")));
        Assert.False(File.Exists(Path.Combine(library, ".api", "endpoint.json")));
    }

    [Theory]
    [InlineData(PlatformKind.MacOS)]
    [InlineData(PlatformKind.Windows)]
    public async Task An_app_with_only_its_data_folder_moved_never_listens_in_the_real_shared_library(PlatformKind os)
    {
        string home = Path.Combine(_temp, "home");
        Directory.CreateDirectory(home);
        var env = new AppPathsEnvironment(os, home, n => n == "STEM_DATA_DIR" ? Path.Combine(_temp, "data") : null, "501");
        await using var app = AppHost.Create(HostOptions.ForTests(_temp));
        var services = new PathsOnly(new AppPaths(env), app.Host.Services);
        var transport = StemSplitterHost.Transport(services, true, os, env);
        Assert.False(transport.Availability.Supported);
        Assert.Empty(Directory.GetFileSystemEntries(home));
    }

    [Fact]
    public async Task Songs_that_could_not_be_moved_leave_the_api_where_other_apps_look_and_the_library_can_still_be_made_there()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var env = new AppPathsEnvironment(PlatformKind.MacOS, Path.Combine(_temp, "home"), _ => null, "501");
        var paths = new AppPaths(env, (shared, older) => new LibraryPlace(older, false, Path.Combine(shared, "songs"), Problem: "Not enough room.", Usual: shared, Sharing: true));
        await using var app = AppHost.Create(HostOptions.ForTests(_temp));
        var transport = StemSplitterHost.Transport(new PathsOnly(paths, app.Host.Services), true, PlatformKind.MacOS, env);
        string library = Path.Combine(_temp, "home", "Music", "Shared Song Library");
        using (transport.Listen("2.2.0"))
        {
            Assert.True(File.Exists(Path.Combine(library, ".api", "endpoint.json")));
            using var opened = new StemLibrary(library, new StemLibraryOptions { Layout = LibraryLayout.Shared });
            Assert.Equal(LibraryAccess.ReadWrite, opened.Access);
        }
    }

    /// <summary>A host's services with other paths.</summary>
    private sealed class PathsOnly(IAppPaths paths, IServiceProvider rest) : IServiceProvider
    {
        public object? GetService(Type type) => type == typeof(IAppPaths) ? paths : rest.GetService(type);
    }

    [Fact]
    public async Task The_library_is_connected_once_the_model_question_is_settled()
    {
        string library = Path.Combine(_temp, "songs");
        var options = HostOptions.ForTests(_temp) with { LibraryRoot = null, SharedLibraryRoot = library };
        await using (var app = AppHost.Create(options))
        {
            var songs = app.Host.Get<ISongSplitter>();
            Assert.Equal(ApiReason.Starting, songs.NotReady);
            Assert.Empty(songs.QueueOf("a"));
            Assert.False(Directory.Exists(library)); // asking opened nothing
            await app.StartAsync();
            Assert.Null(songs.NotReady);
            using (app.Jobs.Pause()) Assert.Equal(ApiReason.LiveBusy, songs.NotReady);
        }
        await using var bare = AppHost.Create(options with { FakeModelMissing = true });
        await bare.StartAsync();
        Assert.Equal(ApiReason.ModelMissing, bare.Host.Get<ISongSplitter>().NotReady);
    }
}
