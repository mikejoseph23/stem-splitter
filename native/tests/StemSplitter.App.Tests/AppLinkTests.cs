using StemSplitter.Core.LocalApi;

namespace StemSplitter.App.Tests;

/// <summary>Links on the command line, which is how Windows delivers them.</summary>
public class AppLinkTests
{
    [Fact]
    public void Behind_a_link_no_switch_counts()
    {
        var plain = AppLaunchOptions.Parse([]);
        var options = AppLaunchOptions.Parse(["stem-splitter://anything", "--mock", "--gallery", "--open", "/etc/passwd"]);
        Assert.Equal(plain with { Link = AppLink.Start }, options);
        Assert.True(AppLaunchOptions.Parse(["--mock"]).Mock);
        Assert.Null(AppLaunchOptions.Parse(["--mock", "stem-splitter://setup"]).Link);
    }
}
