using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Tests;

public class AppPathsTests
{
    private static AppPaths For(PlatformKind os, string home, Dictionary<string, string>? env = null, string uid = "501") =>
        new(new AppPathsEnvironment(os, home, name => env is not null && env.TryGetValue(name, out var v) ? v : null, uid));

    [Fact]
    public void Mac_roots_match_the_contract()
    {
        var p = For(PlatformKind.MacOS, "/Users/m");
        Assert.Equal("/Users/m/Library/Caches/stem-splitter", p.LibraryRoot);
        Assert.Equal("/Users/m/Library/Application Support/stem-splitter", p.DataRoot);
        Assert.Equal("/Users/m/Music/Stem Splitter", p.RecordingsRoot);
        Assert.Equal("/Users/m/Library/Application Support/stem-splitter/ctl.sock", p.ControlEndpoint);
        Assert.Equal("/Users/m/Library/Application Support/stem-splitter/models", p.ModelsRoot);
    }

    [Fact]
    public void Linux_roots_honour_xdg_variables_and_fall_back_to_home()
    {
        var plain = For(PlatformKind.Linux, "/home/m");
        Assert.Equal("/home/m/.cache/stem-splitter", plain.LibraryRoot);
        Assert.Equal("/home/m/.local/share/stem-splitter", plain.DataRoot);
        Assert.Equal("/home/m/Music/Stem Splitter", plain.RecordingsRoot);

        var xdg = For(PlatformKind.Linux, "/home/m", new()
        {
            ["XDG_CACHE_HOME"] = "/c", ["XDG_DATA_HOME"] = "/d", ["XDG_MUSIC_DIR"] = "/mus",
        });
        Assert.Equal("/c/stem-splitter", xdg.LibraryRoot);
        Assert.Equal("/d/stem-splitter", xdg.DataRoot);
        Assert.Equal("/mus/Stem Splitter", xdg.RecordingsRoot);
    }

    [Fact]
    public void Windows_uses_a_named_pipe_and_local_app_data()
    {
        var p = For(PlatformKind.Windows, "C:/Users/m", new() { ["LOCALAPPDATA"] = "C:/L" });
        Assert.EndsWith("stem-splitter" + Path.DirectorySeparatorChar + "cache", p.LibraryRoot);
        Assert.Equal("stem-splitter-ctl", p.ControlEndpoint);
    }

    [Fact]
    public void Environment_overrides_are_used_as_given()
    {
        var p = For(PlatformKind.MacOS, "/Users/m", new() { ["STEM_CACHE_DIR"] = "/tmp/lib", ["STEM_DATA_DIR"] = "/tmp/data" });
        Assert.Equal("/tmp/lib", p.LibraryRoot);
        Assert.Equal("/tmp/data", p.DataRoot);
        Assert.Equal("/tmp/data/models", p.ModelsRoot);
    }

    [Fact]
    public void A_long_data_root_moves_the_socket_to_a_short_path()
    {
        var longRoot = "/tmp/" + new string('x', 120);
        var p = For(PlatformKind.MacOS, "/Users/m", new() { ["STEM_DATA_DIR"] = longRoot }, uid: "777");
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(p.ControlEndpoint) <= AppPaths.MaxSocketPathBytes + 40);
        Assert.Contains("stem-splitter-777", p.ControlEndpoint);
        Assert.EndsWith(".sock", p.ControlEndpoint);
    }

    [Fact]
    public void Two_long_data_roots_never_share_a_socket()
    {
        // The fallback used to be one fixed path per user, so a CLI with its own long STEM_DATA_DIR reached whichever app
        // had started first and ran its commands (even `models install --accept`) in that app's data root.
        string Endpoint(string root) => For(PlatformKind.MacOS, "/Users/m", new() { ["STEM_DATA_DIR"] = root }, uid: "777").ControlEndpoint;
        var a = Endpoint("/tmp/" + new string('x', 120) + "/a/data");
        var b = Endpoint("/tmp/" + new string('x', 120) + "/b/data");
        Assert.NotEqual(a, b);
        Assert.Equal(a, Endpoint("/tmp/" + new string('x', 120) + "/a/data")); // the same root always finds its own host
        foreach (var endpoint in new[] { a, b })
            Assert.True(System.Text.Encoding.UTF8.GetByteCount(endpoint) <= AppPaths.MaxSocketPathBytes + 40, endpoint);
    }

    [Fact]
    public void A_data_root_that_fits_keeps_its_own_socket_beside_its_files()
    {
        var p = For(PlatformKind.MacOS, "/Users/m", new() { ["STEM_DATA_DIR"] = "/tmp/data" });
        Assert.Equal("/tmp/data/ctl.sock", p.ControlEndpoint);
    }
}
