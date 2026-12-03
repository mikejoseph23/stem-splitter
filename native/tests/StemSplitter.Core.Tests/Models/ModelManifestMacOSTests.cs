#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Tests.Models;

/// <summary>
/// One model id with an entry per macOS range (M23): the Sonoma export for macOS 14 and today's export for 15 and later.
/// Each Mac sees, installs and loads only its own.
/// </summary>
public class ModelManifestMacOSTests : IDisposable
{
    private const string Sha14 = "1414141414141414141414141414141414141414141414141414141414141414";
    private const string Sha15 = "1515151515151515151515151515151515151515151515151515151515151515";

    private static string Entry(string name, string sha, string range) =>
        $$"""
        {"id":"htdemucs","engine":"coreml","sources":["drums","bass","other","vocals"],"samplerate":44100,"channels":2,
         "segment_samples":343980,"files":[{"name":"{{name}}","url":"https://example.com/{{name}}.zip","sha256":"{{sha}}","size":10,"unpack":"zip"}]{{range}}}
        """;

    private static readonly string Both = "{\"format\":1,\"models\":["
        + Entry("htdemucs.net.mlpackage", Sha15, ",\"macos_min\":\"15.0\"") + ","
        + Entry("htdemucs.macos14.net.mlpackage", Sha14, ",\"macos_min\":\"14\",\"macos_below\":\"15.0\"") + "]}";

    private readonly ModelTestPaths _paths = new();

    public void Dispose() => _paths.Dispose();

    [Theory]
    [InlineData("14.2", "htdemucs.macos14.net.mlpackage")]
    [InlineData("14.7.1", "htdemucs.macos14.net.mlpackage")]
    [InlineData("15.0", "htdemucs.net.mlpackage")]
    [InlineData("15.7.4", "htdemucs.net.mlpackage")]
    [InlineData("27.2.1", "htdemucs.net.mlpackage")]
    public void Each_mac_sees_only_the_entry_for_its_version(string macOS, string package)
    {
        var mine = ModelManifestParser.Parse(Both).ForSystem(PlatformKind.MacOS, Version.Parse(macOS));

        var entry = Assert.Single(mine.Models);
        Assert.Equal(package, Assert.Single(entry.Files).Name);
    }

    [Fact]
    public void A_mac_older_than_every_range_sees_no_entry_and_another_system_sees_the_first()
    {
        var manifest = ModelManifestParser.Parse(Both);

        Assert.Empty(manifest.ForSystem(PlatformKind.MacOS, new Version(13, 6)).Models);
        Assert.Equal("htdemucs.net.mlpackage", Assert.Single(manifest.ForSystem(PlatformKind.Windows, null).Models).Files[0].Name);
    }

    [Fact]
    public void The_ranges_survive_a_round_trip_and_entries_without_one_are_unchanged()
    {
        var again = ModelManifestParser.Parse(ModelManifestParser.ToJson(ModelManifestParser.Parse(Both)));

        Assert.Equal(new Version(15, 0), again.Models[0].MacOSMin);
        Assert.Null(again.Models[0].MacOSBelow);
        Assert.Equal(new Version(14, 0), again.Models[1].MacOSMin);
        Assert.Equal(new Version(15, 0), again.Models[1].MacOSBelow);
        Assert.True(DefaultManifest.Create(PlatformKind.MacOS).Models[1].IsFor(new Version(14, 2)));
        Assert.True(DefaultManifest.Create(PlatformKind.MacOS).Models[0].IsFor(new Version(15, 0)));
    }

    [Theory]
    [InlineData("", ",\"macos_min\":\"14.0\"", "needs \"macos_min\" or \"macos_below\" on both")]
    [InlineData(",\"macos_min\":\"15.0\"", ",\"macos_min\":\"14.0\"", "two entries for the same macOS")]
    [InlineData(",\"macos_min\":\"15.0\"", ",\"macos_min\":\"14.0\",\"macos_below\":\"15.1\"", "two entries for the same macOS")]
    [InlineData(",\"macos_min\":\"15.0\",\"macos_below\":\"14.0\"", ",\"macos_below\":\"13.0\"", "for no macOS at all")]
    [InlineData(",\"macos_min\":\"fifteen\"", ",\"macos_below\":\"15.0\"", "not a macOS version")]
    public void Two_entries_for_one_id_must_name_ranges_that_do_not_overlap(string first, string second, string error)
    {
        string json = "{\"format\":1,\"models\":[" + Entry("a.mlpackage", Sha15, first) + "," + Entry("b.mlpackage", Sha14, second) + "]}";

        var ex = Assert.Throws<ModelManifestException>(() => ModelManifestParser.Parse(json));

        Assert.Contains(error, ex.Message);
    }

    [Fact]
    public async Task The_store_lists_and_finds_only_this_macs_entry()
    {
        ModelTestData.WriteManifest(_paths, Both);
        using var sonoma = new ModelStore(_paths, new ModelStoreOptions { Platform = PlatformKind.MacOS, MacOSVersion = new Version(14, 2) });
        using var sequoia = new ModelStore(_paths, new ModelStoreOptions { Platform = PlatformKind.MacOS, MacOSVersion = new Version(15, 7, 4) });

        var onSonoma = Assert.Single(await sonoma.ListAsync());
        var onSequoia = Assert.Single(await sequoia.ListAsync());

        Assert.Equal("htdemucs.macos14.net.mlpackage", onSonoma.Entry.Files[0].Name);
        Assert.Equal("htdemucs.net.mlpackage", onSequoia.Entry.Files[0].Name);
    }
}
