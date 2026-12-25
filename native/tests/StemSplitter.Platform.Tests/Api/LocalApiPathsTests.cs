using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Tests.Api;

public class LocalApiPathsTests
{
    private static LocalApiPaths? For(PlatformKind os, string home, Dictionary<string, string>? env = null, string user = "S-1-5-21-1-2-3-1001") =>
        new AppPathsEnvironment(os, home, name => env is not null && env.TryGetValue(name, out var v) ? v : null, user) is var e ? LocalApiPaths.From(new AppPaths(e), e) : null;

    [Fact]
    public void The_places_are_the_contracts()
    {
        Assert.Equal("/x/songs/.api", For(PlatformKind.MacOS, "/Users/m", new() { ["STEM_LIBRARY_DIR"] = "/x/songs" })!.EndpointFolder);
        Assert.Equal("/Users/m/songs/.api", For(PlatformKind.MacOS, "/Users/m", new() { ["STEM_LIBRARY_DIR"] = "~/songs" })!.EndpointFolder);

        // The account's own library, wherever AppPaths puts it: the plain pipe name.
        var env = new AppPathsEnvironment(PlatformKind.Windows, @"C:\Users\m", _ => null, "S-1-5-21-1-2-3-1001");
        var own = LocalApiPaths.From(new SharedPaths(@"C:\Users\m\AppData\Local\Shared Song Library"), env)!;
        Assert.Equal((@"C:\Users\m\AppData\Local\Shared Song Library\.api", "stem-splitter-api-S-1-5-21-1-2-3-1001"), (own.EndpointFolder, own.PipeName));
    }

    private sealed record SharedPaths(string LibraryRoot) : IAppPaths
    {
        public bool LibraryIsShared => true;
        public string DataRoot => "";
        public string ModelsRoot => "";
        public string LogsRoot => "";
        public string SettingsFile => "";
        public string ControlEndpoint => "";
        public string RecordingsRoot => "";
    }

    [Fact]
    public void A_plain_folder_of_songs_has_no_local_api() =>
        Assert.Null(For(PlatformKind.MacOS, "/Users/m", new() { ["STEM_CACHE_DIR"] = "/tmp/x", ["STEM_LIBRARY_DIR"] = "/x" }));

    [Fact]
    public void Another_library_has_a_pipe_of_its_own_however_its_path_is_written()
    {
        // The value in docs/local-api.md: SHA-256 of "c:\songs\shared".
        const string expected = "13e1bf688fee";
        Assert.Equal(expected, LocalApiPaths.PathId(@"C:\Songs\Shared"));
        Assert.Equal(expected, LocalApiPaths.PathId(@"c:\songs\shared\"));
        Assert.Equal(expected, LocalApiPaths.PathId("C:/Songs/Shared"));
        Assert.NotEqual(expected, LocalApiPaths.PathId(@"C:\Songs\Shared2"));
        Assert.EndsWith("-1001-" + expected, For(PlatformKind.Windows, @"C:\Users\m", new() { ["STEM_LIBRARY_DIR"] = @"C:\Songs\Shared" })!.PipeName);
    }
}
