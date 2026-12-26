using StemSplitter.Core.Library;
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
        Assert.Equal("/Users/m/Library/Caches/stem-splitter", p.LibraryRoot); // until the person shares the songs
        Assert.Equal("/Users/m/Music/Shared Song Library", p.SharedLibraryRoot);
        Assert.False(p.SharingIsOn);
        Assert.Equal("/Users/m/Library/Application Support/stem-splitter", p.DataRoot);
        Assert.Equal("/Users/m/Music/Stem Splitter", p.RecordingsRoot);
        Assert.Equal("/Users/m/Library/Application Support/stem-splitter/ctl.sock", p.ControlEndpoint);
        Assert.Equal("/Users/m/Library/Application Support/stem-splitter/models", p.ModelsRoot);
    }

    [Fact]
    public void Recordings_follow_the_data_folder_an_experiment_sets_and_have_an_override_of_their_own()
    {
        // An experiment sets STEM_DATA_DIR and must never write into the real Music folder (a Windows test once did).
        var moved = For(PlatformKind.MacOS, "/Users/m", new() { ["STEM_DATA_DIR"] = "/tmp/x/data" });
        Assert.Equal("/tmp/x/data/recordings", moved.RecordingsRoot);
        var own = For(PlatformKind.MacOS, "/Users/m", new() { ["STEM_DATA_DIR"] = "/tmp/x/data", ["STEM_RECORDINGS_DIR"] = "/tmp/x/rec" });
        Assert.Equal("/tmp/x/rec", own.RecordingsRoot);
        var onlyRecordings = For(PlatformKind.Linux, "/home/m", new() { ["STEM_RECORDINGS_DIR"] = "/r" });
        Assert.Equal("/r", onlyRecordings.RecordingsRoot);
        Assert.Equal("/home/m/.local/share/stem-splitter", onlyRecordings.DataRoot);

        var win = For(PlatformKind.Windows, @"C:\Users\m", new() { ["STEM_DATA_DIR"] = @"C:\work\data", ["USERPROFILE"] = @"C:\Users\m" });
        Assert.Equal(@"C:\work\data\recordings", win.RecordingsRoot);
    }

    [Fact]
    public void Linux_roots_honour_xdg_variables_and_fall_back_to_home()
    {
        var plain = For(PlatformKind.Linux, "/home/m");
        Assert.Equal("/home/m/.cache/stem-splitter", plain.LibraryRoot);
        Assert.Equal("/home/m/.local/share/shared-song-library", plain.SharedLibraryRoot);
        Assert.Equal("/home/m/.local/share/stem-splitter", plain.DataRoot);
        Assert.Equal("/home/m/Music/Stem Splitter", plain.RecordingsRoot);

        var xdg = For(PlatformKind.Linux, "/home/m", new()
        {
            ["XDG_CACHE_HOME"] = "/c", ["XDG_DATA_HOME"] = "/d", ["XDG_MUSIC_DIR"] = "/mus",
        });
        Assert.Equal("/c/stem-splitter", xdg.LibraryRoot);
        Assert.Equal("/d/shared-song-library", xdg.SharedLibraryRoot);
        Assert.Equal("/d/stem-splitter", xdg.DataRoot);
        Assert.Equal("/mus/Stem Splitter", xdg.RecordingsRoot);
    }

    [Fact]
    public void Windows_roots_match_the_contract_with_backslashes_on_every_machine()
    {
        var p = For(PlatformKind.Windows, @"C:\Users\m", new() { ["LOCALAPPDATA"] = @"C:\Users\m\AppData\Local", ["USERPROFILE"] = @"C:\Users\m" }, uid: "S-1-5-21-1");
        Assert.Equal(@"C:\Users\m\AppData\Local\Shared Song Library", p.SharedLibraryRoot);
        Assert.Equal(@"C:\Users\m\AppData\Local\stem-splitter\cache", p.LibraryRoot);
        Assert.Equal(@"C:\Users\m\AppData\Local\stem-splitter\data", p.DataRoot);
        Assert.Equal(@"C:\Users\m\AppData\Local\stem-splitter\data\models", p.ModelsRoot);
        Assert.Equal(@"C:\Users\m\AppData\Local\stem-splitter\data\settings.json", p.SettingsFile);
        Assert.Equal(@"C:\Users\m\Music\Stem Splitter", p.RecordingsRoot);

        // With LOCALAPPDATA unset: the profile's AppData\Local (docs/library-format.md).
        var bare = For(PlatformKind.Windows, @"C:\Users\m", new() { ["USERPROFILE"] = @"C:\Users\m" });
        Assert.Equal(@"C:\Users\m\AppData\Local\Shared Song Library", bare.SharedLibraryRoot);
    }

    [Fact]
    public void Windows_names_one_pipe_per_user_and_data_root()
    {
        string Pipe(string root, string uid = "S-1-5-21-1") =>
            For(PlatformKind.Windows, @"C:\Users\m", new() { ["STEM_DATA_DIR"] = root }, uid).ControlEndpoint;
        var a = Pipe(@"C:\work\a\data");
        Assert.StartsWith(AppPaths.PipePrefix, a);
        Assert.Matches("^stem-splitter-ctl-[0-9a-f]{12}$", a);
        Assert.NotEqual(a, Pipe(@"C:\work\b\data"));        // another data root, another host
        Assert.NotEqual(a, Pipe(@"C:\work\a\data", "S-1-5-21-2")); // another user, another pipe
        if (!OperatingSystem.IsWindows())                     // GetFullPath would resolve these against this machine's own drive
        {
            Assert.Equal(a, Pipe(@"C:\WORK\A\Data\"));      // Windows paths ignore case and a trailing separator
            Assert.Equal(a, Pipe("C:/work/a/data"));          // and take either slash
        }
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
    public void A_plain_folder_wins_over_a_shared_library_and_the_default_is_the_older_one()
    {
        (string, bool) Library(PlatformKind os, string home, Dictionary<string, string> env) =>
            For(os, home, env) is var p ? (p.LibraryRoot, p.LibraryIsShared) : default;
        Assert.Equal(("/Users/m/Library/Caches/stem-splitter", false), Library(PlatformKind.MacOS, "/Users/m", new()));
        Assert.Equal(("/tmp/shared", true), Library(PlatformKind.MacOS, "/Users/m", new() { ["STEM_LIBRARY_DIR"] = "/tmp/shared" }));
        Assert.Equal(("/tmp/lib", false),
            Library(PlatformKind.MacOS, "/Users/m", new() { ["STEM_LIBRARY_DIR"] = "/tmp/shared", ["STEM_CACHE_DIR"] = "/tmp/lib" }));
        Assert.Equal(("/tmp/shared", true),
            Library(PlatformKind.MacOS, "/Users/m", new() { ["STEM_LIBRARY_DIR"] = "/tmp/shared", ["STEM_CACHE_DIR"] = "" }));
        Assert.Equal(("/home/m/songs", true), Library(PlatformKind.Linux, "/home/m", new() { ["STEM_LIBRARY_DIR"] = "~/songs" }));
        Assert.Equal((@"C:\Users\m\songs", false), Library(PlatformKind.Windows, @"C:\Users\m", new() { ["STEM_CACHE_DIR"] = @"~\songs" }));
    }

    [Theory]
    [InlineData("STEM_CACHE_DIR", false)]
    [InlineData("STEM_LIBRARY_DIR", true)]
    [InlineData("STEM_DATA_DIR", false, "/tmp/x/library")]
    public void A_folder_named_by_a_variable_is_never_compared_with_another_one_and_nothing_moves_into_it(string variable, bool shared, string expected = "/tmp/x")
    {
        var p = new AppPaths(new AppPathsEnvironment(PlatformKind.MacOS, "/Users/m", n => n == variable ? "/tmp/x" : null, "501"),
            (_, _) => throw new InvalidOperationException("asked"));
        Assert.Equal(new LibraryPlace(expected, shared), p.Library);
        Assert.Equal(shared ? expected : null, p.SharedLibraryRoot);
    }

    [Fact]
    public void Which_usual_folder_is_used_is_asked_once_and_only_when_needed()
    {
        int asked = 0;
        var p = new AppPaths(new AppPathsEnvironment(PlatformKind.MacOS, "/Users/m", _ => null, "501"), (shared, older) =>
        {
            asked++;
            return new LibraryPlace(older, false, shared);
        });
        Assert.NotEmpty(p.DataRoot + p.ControlEndpoint + p.RecordingsRoot);
        Assert.Equal(0, asked);
        Assert.Equal(("/Users/m/Library/Caches/stem-splitter", false), (p.LibraryRoot, p.LibraryIsShared));
        Assert.Equal(1, asked);
    }

    [Fact]
    public void A_windows_data_root_given_with_forward_slashes_still_joins_cleanly()
    {
        var p = For(PlatformKind.Windows, @"C:\Users\m", new() { ["STEM_DATA_DIR"] = "C:/tmp/data/" });
        Assert.Equal("C:/tmp/data/models", p.ModelsRoot);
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
