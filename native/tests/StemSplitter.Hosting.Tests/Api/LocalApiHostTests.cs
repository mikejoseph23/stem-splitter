#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Engine;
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
    public async Task Until_the_library_and_the_question_are_connected_the_app_says_no()
    {
        await using var app = AppHost.Create(HostOptions.ForTests(_temp));
        Assert.Equal(ApiReason.LibraryUnavailable, app.Host.Get<ISongSplitter>().NotReady);
        Assert.Equal(ApprovalState.Denied, await app.Host.Get<ApprovalDesk>().AskAsync(ApiRig.Pmo, CancellationToken.None));
    }

    [Theory]
    [InlineData(PlatformKind.Linux, null)]
    [InlineData(PlatformKind.Linux, "/tmp/x")]
    [InlineData(PlatformKind.MacOS, "/tmp/x")]
    [InlineData(PlatformKind.Windows, @"C:\x")]
    public async Task Linux_and_a_plain_folder_of_songs_have_no_local_api_and_say_so(PlatformKind os, string? cacheDir)
    {
        await using var app = AppHost.Create(HostOptions.ForTests(_temp));
        var env = new AppPathsEnvironment(os, _temp, n => n == "STEM_CACHE_DIR" ? cacheDir : null, "1");
        var transport = StemSplitterHost.Transport(app.Host.Services, true, os, env);
        Assert.False(transport.Availability.Supported);
        Assert.Contains(os == PlatformKind.Linux ? "Linux" : "STEM_CACHE_DIR", transport.Availability.Reason);
    }

    [Fact]
    public async Task A_Mac_listens_in_the_shared_library()
    {
        if (!OperatingSystem.IsMacOS()) return;
        await using var app = AppHost.Create(HostOptions.ForTests(_temp));
        string library = Path.Combine(_temp, "songs");
        var env = new AppPathsEnvironment(PlatformKind.MacOS, _temp, n => n == "STEM_LIBRARY_DIR" ? library : null, "501");
        var transport = StemSplitterHost.Transport(app.Host.Services, true, PlatformKind.MacOS, env);
        Assert.IsType<LoopbackTransport>(transport);
        using (transport.Listen("2.2.0")) Assert.True(File.Exists(Path.Combine(library, ".api", "endpoint.json")));
        Assert.False(File.Exists(Path.Combine(library, ".api", "endpoint.json")));
    }
}
