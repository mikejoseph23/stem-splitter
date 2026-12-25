using StemSplitter.Core.LocalApi;

namespace StemSplitter.Core.Tests.LocalApi;

/// <summary>docs/local-api.md, "Links": two links and nothing else, because any web page can open one.</summary>
public class AppLinksTests
{
    [Theory]
    [InlineData("stem-splitter://setup", AppLink.Setup)]
    [InlineData("STEM-SPLITTER://Setup/", AppLink.Setup)]
    [InlineData("stem-splitter://setup?install=true#now", AppLink.Setup)]
    [InlineData("stem-splitter-dev://setup", AppLink.Setup)]
    [InlineData("stem-splitter://start", AppLink.Start)]
    [InlineData("stem-splitter://", AppLink.Start)]
    [InlineData("stem-splitter:", AppLink.Start)]
    [InlineData("stem-splitter:setup", AppLink.Start)]
    [InlineData("stem-splitter://setup/../../x", AppLink.Start)]
    [InlineData("stem-splitter://setup%00", AppLink.Start)]
    [InlineData("stem-splitter://split?song=9121de8acf83f7a9-htdemucs", AppLink.Start)]
    [InlineData("stem-splitter://setup\" --mock \"", AppLink.Start)]
    public void A_link_is_setup_or_start(string link, AppLink expected) => Assert.Equal(expected, AppLinks.Parse(link));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("setup")]
    [InlineData("--mock")]
    [InlineData("https://example.com/stem-splitter://setup")]
    [InlineData("stem-splitters://setup")]
    [InlineData(" stem-splitter://setup")]
    public void Anything_else_is_no_link(string? text) => Assert.Null(AppLinks.Parse(text));

    [Fact]
    public void Only_the_first_argument_can_be_a_link()
    {
        Assert.Equal(AppLink.Setup, AppLinks.FromArguments(["stem-splitter://setup", "--mock"]));
        Assert.Null(AppLinks.FromArguments(["--open", "stem-splitter://setup"]));
        Assert.Null(AppLinks.FromArguments([]));
    }
}
