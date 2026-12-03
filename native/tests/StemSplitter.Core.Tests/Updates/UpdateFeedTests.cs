using StemSplitter.Core.Updates;

namespace StemSplitter.Core.Tests.Updates;

/// <summary>The two update files: update.json beside the program and the latest-&lt;rid&gt;.json feed. What decides what is offered.</summary>
public class UpdateFeedTests
{
    private const string Sha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public void A_release_channel_names_the_feed_build_and_publisher()
    {
        var c = UpdateChannel.Parse("""{"format":1,"feed":"https://www.iadev.net/stem-splitter/latest-win-x64.json","version":"1.1.0","build":3,"requireSignature":true,"publisher":"Interapp Development, Inc."}""");
        Assert.Equal(new Uri("https://www.iadev.net/stem-splitter/latest-win-x64.json"), c.Feed);
        Assert.Equal(3, c.Build);
        Assert.True(c.RequireSignature);
        Assert.Equal("Interapp Development, Inc.", c.Publisher);
    }

    [Theory]
    [InlineData("""{"format":1,"feed":"http://www.iadev.net/latest.json","version":"1","build":3,"publisher":"P"}""", "not https")]
    [InlineData("""{"format":1,"feed":"https://x/latest.json","version":"1","build":3}""", "no publisher")]
    [InlineData("""{"format":1,"feed":"https://x/latest.json","version":"1","build":0,"publisher":"P"}""", "above zero")]
    [InlineData("""{"format":2,"feed":"https://x/latest.json","version":"1","build":3,"publisher":"P"}""", "format 2")]
    [InlineData("""not json""", "not valid JSON")]
    public void A_channel_that_cannot_be_trusted_is_refused_with_a_sentence(string json, string expected)
    {
        var ex = Assert.Throws<UpdateFeedException>(() => UpdateChannel.Parse(json));
        Assert.Contains(expected, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Signature_is_required_unless_the_test_build_says_false_and_a_loopback_feed_is_allowed()
    {
        var c = UpdateChannel.Parse("""{"format":1,"feed":"http://127.0.0.1:8765/latest-win-x64.json","version":"1.1.0","build":3,"requireSignature":false}""");
        Assert.False(c.RequireSignature);
        Assert.Null(c.Publisher);
        Assert.True(c.Feed.IsLoopback);
    }

    [Fact]
    public void A_dev_build_without_the_file_has_no_channel()
    {
        string dir = Directory.CreateTempSubdirectory("stem-channel").FullName;
        try
        {
            Assert.Null(UpdateChannel.FromProgramFolder(dir));
            Assert.Null(FeedUpdates.ReadChannel(dir, out var none));
            Assert.Null(none);
            File.WriteAllText(Path.Combine(dir, UpdateChannel.FileName), "{");
            Assert.Null(FeedUpdates.ReadChannel(dir, out var problem));
            Assert.Contains("not valid JSON", problem, StringComparison.Ordinal);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void A_feed_item_carries_what_the_download_is_checked_against()
    {
        var item = UpdateFeedItem.Parse($$"""{"format":1,"version":"1.1.1","build":"4","url":"https://www.iadev.net/stem-splitter/StemSplitter-1.1.1-x64.msi","sha256":"{{Sha.ToUpperInvariant()}}","size":61234567,"notes":"https://www.iadev.net/stem-splitter/release-notes-1.1.1.html","minimumOsVersion":"10.0.19041","published":"2026-12-03T18:00:00Z"}""");
        Assert.Equal(4, item.Build);
        Assert.Equal(Sha, item.Sha256); // compared lowercase
        Assert.Equal(61234567, item.Size);
        Assert.Equal(new Version(10, 0, 19041), item.MinimumOsVersion);
        Assert.NotNull(item.Notes);
        Assert.Null(item.Signature); // the Windows feed has none: the MSI carries Authenticode inside
    }

    [Fact]
    public void A_linux_feed_item_carries_the_appimages_ed25519_signature()
    {
        var item = UpdateFeedItem.Parse($$"""{"format":1,"version":"1.1.1","build":4,"url":"https://www.iadev.net/stem-splitter/StemSplitter-1.1.1-x86_64.AppImage","sha256":"{{Sha}}","size":99,"edSignature":" c2ln== "}""");
        Assert.Equal("c2ln==", item.Signature);
        Assert.Null(item.MinimumOsVersion);
    }

    [Theory]
    [InlineData("http://www.iadev.net/x.msi", Sha, "not https")]
    [InlineData("https://www.iadev.net/x.msi", "abc", "64 hexadecimal")]
    [InlineData("ftp://www.iadev.net/x.msi", Sha, "not https")]
    public void A_feed_item_with_an_unsafe_url_or_bad_hash_is_refused(string url, string sha, string expected)
    {
        var ex = Assert.Throws<UpdateFeedException>(() => UpdateFeedItem.Parse($$"""{"format":1,"version":"1","build":4,"url":"{{url}}","sha256":"{{sha}}","size":10}"""));
        Assert.Contains(expected, ex.Message, StringComparison.Ordinal);
    }
}
