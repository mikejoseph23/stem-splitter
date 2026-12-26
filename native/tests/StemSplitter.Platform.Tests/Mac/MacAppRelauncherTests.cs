using StemSplitter.Platform.Mac;

namespace StemSplitter.Platform.Tests.Mac;

public class MacAppRelauncherTests
{
    [Fact]
    public void The_bundle_is_found_only_around_an_app_executable()
    {
        // Path.GetDirectoryName writes the OS's own separator, so the Windows lane gets backslashes back.
        Assert.Equal("/Apps/Stem Splitter.app", MacAppRelauncher.BundleOf("/Apps/Stem Splitter.app/Contents/MacOS/Stem Splitter")?.Replace('\\', '/'));
        Assert.Null(MacAppRelauncher.BundleOf("/repo/native/artifacts/bin/StemSplitter.App/debug/StemSplitter.App"));
        Assert.Null(MacAppRelauncher.BundleOf(null));
        Assert.False(new MacAppRelauncher("/usr/local/bin/stem-splitter").Supported.Supported);
    }

    [Fact]
    public void The_new_copy_gets_this_ones_STEM_environment_with_the_changes()
    {
        var current = new Dictionary<string, string> { ["STEM_DATA_DIR"] = "/tmp/d", ["STEM_DEMO"] = "1" };
        var args = MacAppRelauncher.Arguments(42, "/Apps/S.app", current, new Dictionary<string, string?> { ["STEM_DEMO"] = null, ["STEM_LANGUAGE"] = "en" });

        Assert.Equal(["-c", MacAppRelauncher.Script, "relaunch", "42", "-n", "/Apps/S.app",
            "--env", "STEM_DATA_DIR=/tmp/d", "--env", "STEM_LANGUAGE=en"], args);
    }

    [Fact]
    public void After_Allow_it_opens_behind_the_app_the_person_is_in()
    {
        var args = MacAppRelauncher.Arguments(42, "/Apps/S.app", new Dictionary<string, string> { ["HOME"] = "/tmp/h" }, new Dictionary<string, string?>(), behind: true);
        Assert.Equal(["-n", "/Apps/S.app", "--env", "HOME=/tmp/h", "-g", "--args", "--behind"], args.Skip(4));
    }
}
