#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;
using static StemSplitter.Core.Tests.Models.ModelTestData;
using static StemSplitter.Core.Tests.Models.TemplateFillerTests;

namespace StemSplitter.Core.Tests.Models;

/// <summary>
/// One model id with an entry per system (W2, manifest format 3): the Mac builds the Core ML packages, Windows the ONNX
/// package, from the same checkpoint behind the same consent. Each machine sees, installs and loads only its own.
/// </summary>
public class ModelManifestPlatformTests : IDisposable
{
    private const string Sha = "1515151515151515151515151515151515151515151515151515151515151515";

    private readonly ModelTestPaths _paths = new();

    public void Dispose() => _paths.Dispose();

    private static string Entry(string name, string engine, string extra) =>
        $$"""
        {"id":"htdemucs","engine":"{{engine}}","sources":["drums","bass","other","vocals"],"samplerate":44100,"channels":2,
         "segment_samples":343980,"files":[{"name":"{{name}}","url":"https://example.com/{{name}}.zip","sha256":"{{Sha}}","size":10,"unpack":"zip"}]{{extra}}}
        """;

    private static readonly string Mixed = "{\"format\":3,\"models\":["
        + Entry("htdemucs.net.mlpackage", "coreml", ",\"macos_min\":\"15.0\"") + ","
        + Entry("htdemucs.macos14.net.mlpackage", "coreml", ",\"macos_min\":\"14.0\",\"macos_below\":\"15.0\"") + ","
        + Entry("htdemucs.net.onnxpackage", "onnx", ",\"os\":\"windows\"") + "]}";

    [Theory]
    [InlineData(PlatformKind.MacOS, "15.7.4", "htdemucs.net.mlpackage")]
    [InlineData(PlatformKind.MacOS, "14.2", "htdemucs.macos14.net.mlpackage")]
    [InlineData(PlatformKind.Windows, null, "htdemucs.net.onnxpackage")]
    [InlineData(PlatformKind.Linux, null, "htdemucs.net.mlpackage")] // none for Linux here: the first, so the engine can say why
    public void Each_system_sees_only_its_own_entry(PlatformKind platform, string? macOS, string package)
    {
        var mine = ModelManifestParser.Parse(Mixed).ForSystem(platform, macOS is null ? null : Version.Parse(macOS));

        Assert.Equal(package, Assert.Single(Assert.Single(mine.Models).Files).Name);
    }

    [Fact]
    public void A_mac_never_sees_an_entry_for_another_system_even_when_it_has_no_entry_of_its_own()
    {
        string json = "{\"format\":3,\"models\":[" + Entry("htdemucs.net.onnxpackage", "onnx", ",\"os\":\"windows\"") + "]}";

        Assert.Empty(ModelManifestParser.Parse(json).ForSystem(PlatformKind.MacOS, new Version(15, 2)).Models);
    }

    [Fact]
    public void The_os_survives_a_round_trip()
    {
        var again = ModelManifestParser.Parse(ModelManifestParser.ToJson(ModelManifestParser.Parse(Mixed)));

        Assert.Equal(new PlatformKind?[] { null, null, PlatformKind.Windows }, again.Models.Select(m => m.OS));
        Assert.Contains("\"os\": \"windows\"", ModelManifestParser.ToJson(again));
    }

    [Theory]
    [InlineData(2, ",\"os\":\"windows\"", "", "needs manifest format 3")]
    [InlineData(3, ",\"os\":\"amiga\"", "", "\"os\" this app does not know")]
    [InlineData(3, ",\"os\":\"windows\",\"macos_min\":\"15.0\"", "", "is for windows but has a macOS range")]
    [InlineData(3, ",\"os\":\"windows\"", ",\"os\":\"windows\"", "two entries for windows")]
    [InlineData(3, ",\"os\":\"windows\"", "", "two entries for windows")] // the second, without an os, is for every system
    [InlineData(3, "", "", "appears twice")]
    [InlineData(3, ",\"os\":\"macos\",\"macos_min\":\"14.0\"", ",\"macos_min\":\"14.5\"", "two entries for the same macOS")]
    public void Entries_for_one_id_must_be_for_different_systems_or_macOS_ranges(int format, string first, string second, string error)
    {
        string json = $"{{\"format\":{format},\"models\":[" + Entry("a.onnxpackage", "onnx", first) + "," + Entry("b.onnxpackage", "onnx", second) + "]}";

        var ex = Assert.Throws<ModelManifestException>(() => ModelManifestParser.Parse(json));

        Assert.Contains(error, ex.Message);
    }

    [Fact]
    public void An_entry_for_the_mac_with_its_os_and_ranges_sits_beside_a_windows_one()
    {
        string json = "{\"format\":3,\"models\":["
            + Entry("a.mlpackage", "coreml", ",\"os\":\"macos\",\"macos_min\":\"15.0\"") + ","
            + Entry("b.mlpackage", "coreml", ",\"os\":\"macos\",\"macos_min\":\"14.0\",\"macos_below\":\"15.0\"") + ","
            + Entry("c.onnxpackage", "onnx", ",\"os\":\"windows\"") + "]}";

        var manifest = ModelManifestParser.Parse(json);

        Assert.Equal(3, manifest.Models.Count);
        Assert.Equal("b.mlpackage", manifest.ForSystem(PlatformKind.MacOS, new Version(14, 6)).Models[0].Files[0].Name);
        Assert.Equal("c.onnxpackage", manifest.ForSystem(PlatformKind.Windows, null).Models[0].Files[0].Name);
    }

    // ---------------------------------------------------------------- the default manifest per system

    [Fact]
    public void The_mac_default_is_unchanged_by_the_windows_entry()
    {
        // Byte for byte what D7 wrote: format 2, no "os", the two Core ML packages and their pins.
        var mac = DefaultManifest.Create(PlatformKind.MacOS);
        string json = ModelManifestParser.ToJson(mac);

        Assert.Equal(ModelManifest.BuildFormat, mac.Format);
        Assert.DoesNotContain("\"os\"", json);
        Assert.DoesNotContain("onnx", json);
        Assert.Equal(new[] { "833d36cc375522a0bd6e7f4fe5b529191bde91f8866be6995a863b7cac107422", "8d9ec45ffd7926ae452dadba36b261d9b19b11f1655671508029dff1a6257123" },
            mac.Models.Select(m => m.Files[0].Build!.TreeSha256));
        Assert.All(mac.Models, m => Assert.Equal(DefaultManifest.CoreMLEngine, m.Engine));
    }

    [Fact]
    public void The_windows_default_offers_the_onnx_package_built_from_the_same_checkpoint()
    {
        var win = DefaultManifest.Create(PlatformKind.Windows);
        var back = ModelManifestParser.Parse(ModelManifestParser.ToJson(win));

        Assert.Equal(ModelManifest.PlatformFormat, back.Format);
        var entry = Assert.Single(back.Models);
        Assert.Equal(("htdemucs", "onnx", PlatformKind.Windows), (entry.Id, entry.Engine, entry.OS!.Value));
        Assert.Equal(DefaultManifest.DemucsLicenseNote, entry.LicenseNote);
        Assert.False(entry.HasMacOSRange);
        var file = Assert.Single(entry.Files);
        Assert.Equal("htdemucs.net.onnxpackage", file.Name);
        var build = file.Build!;
        Assert.Equal(DefaultManifest.HtdemucsCheckpoint, build.Checkpoint);
        Assert.Equal("bundle:templates/htdemucs.net.onnxpackage.zip", build.Template.Url);
        Assert.Equal("bundle:templates/htdemucs.net.onnxpackage.mapping.json", build.Mapping.Url);
        Assert.Equal("55662470173e4650fbba8a183fc43bd54642cd2b998880d387386c8c3612be15", build.TreeSha256);
        Assert.Equal(DefaultManifest.HtdemucsOnnxPackage.Build, build);
    }

    [Fact]
    public void The_linux_default_offers_the_same_onnx_package_and_leaves_the_windows_one_byte_for_byte()
    {
        // L1: one entry for Linux, the same template, mapping and finished model as Windows, with "os": "linux".
        var linux = DefaultManifest.Create(PlatformKind.Linux);
        var back = ModelManifestParser.Parse(ModelManifestParser.ToJson(linux));

        Assert.Equal(ModelManifest.PlatformFormat, back.Format);
        var entry = Assert.Single(back.Models);
        Assert.Equal(("htdemucs", "onnx", PlatformKind.Linux), (entry.Id, entry.Engine, entry.OS!.Value));
        Assert.Equal(DefaultManifest.DemucsLicenseNote, entry.LicenseNote);
        Assert.Equal(DefaultManifest.HtdemucsOnnxPackage.Build, Assert.Single(entry.Files).Build);
        Assert.Equal("htdemucs.net.onnxpackage", entry.Files[0].Name);

        // The Windows and Mac first-run manifests are what they were: only the "os" differs between Windows and Linux.
        string windowsJson = ModelManifestParser.ToJson(DefaultManifest.Create(PlatformKind.Windows));
        Assert.Equal(windowsJson.Replace("\"os\": \"windows\"", "\"os\": \"linux\"", StringComparison.Ordinal), ModelManifestParser.ToJson(linux));
        Assert.DoesNotContain("linux", windowsJson);
        Assert.DoesNotContain("linux", ModelManifestParser.ToJson(DefaultManifest.Create(PlatformKind.MacOS)));
    }

    [Fact]
    public async Task A_linux_store_writes_the_linux_default_and_asks_for_the_same_consent()
    {
        using var store = new ModelStore(_paths, new ModelStoreOptions { Platform = PlatformKind.Linux, MacOSVersion = null },
            consent: new ModelConsentStore(_paths, new ManualClock()));

        var status = Assert.Single(await store.ListAsync());
        Assert.Equal(("htdemucs.net.onnxpackage", "onnx"), (status.Entry.Files[0].Name, status.Entry.Engine));
        Assert.True(status.BuildsFromCheckpoint);
        Assert.Contains("\"os\": \"linux\"", await File.ReadAllTextAsync(Path.Combine(_paths.ModelsRoot, "manifest.json")));
        var ex = await Assert.ThrowsAsync<ModelStoreException>(() => store.InstallAsync("htdemucs"));
        Assert.Equal(ModelStoreErrorKind.ConsentRequired, ex.Kind);
    }

    [Fact]
    public async Task A_windows_store_writes_the_windows_default_and_asks_for_the_same_consent()
    {
        using var store = new ModelStore(_paths, new ModelStoreOptions { Platform = PlatformKind.Windows, MacOSVersion = null },
            consent: new ModelConsentStore(_paths, new ManualClock()));

        var status = Assert.Single(await store.ListAsync());
        Assert.Equal("htdemucs.net.onnxpackage", status.Entry.Files[0].Name);
        Assert.True(status.BuildsFromCheckpoint);
        Assert.False(status.Installed);
        Assert.Contains("\"os\": \"windows\"", await File.ReadAllTextAsync(Path.Combine(_paths.ModelsRoot, "manifest.json")));

        var ex = await Assert.ThrowsAsync<ModelStoreException>(() => store.InstallAsync("htdemucs"));
        Assert.Equal(ModelStoreErrorKind.ConsentRequired, ex.Kind);
        Assert.Contains("dl.fbaipublicfiles.com", ex.Message);
    }

    [Fact]
    public async Task A_windows_store_builds_its_own_entry_and_leaves_the_mac_one_alone()
    {
        // The golden template stands in for the ONNX package (the store does not care what the package holds): one
        // Core ML entry for the Mac and one for Windows, and the Windows store builds only its own.
        string bundle = Path.Combine(_paths.Scratch, "Resources");
        Directory.CreateDirectory(Path.Combine(bundle, "templates"));
        File.Copy(GoldenPath("template.zip"), Path.Combine(bundle, "templates", "tiny.package.zip"));
        File.Copy(GoldenPath("mapping.json"), Path.Combine(bundle, "templates", "tiny.package.mapping.json"));
        byte[] checkpoint = File.ReadAllBytes(GoldenPath("checkpoint.th"));
        string checkpointPath = Path.Combine(_paths.Scratch, "checkpoint.th");
        File.WriteAllBytes(checkpointPath, checkpoint);
        using var expected = GoldenFiles.Json("model-template", "expected.json");
        string tree = expected.RootElement.GetProperty("tree_sha256").GetString()!;
        string BuildEntry(string extra) => $$$"""
            {"id":"tiny","engine":"onnx","sources":["a","b"],"samplerate":44100,"channels":2,"segment_samples":1000,
              "files":[{"name":"tiny.package","build":{
                "checkpoint":{"url":"{{{new Uri(checkpointPath).AbsoluteUri}}}","sha256":"{{{ModelTestData.Sha(checkpoint)}}}","size":{{{checkpoint.Length}}}},
                "template":{"url":"bundle:templates/tiny.package.zip","sha256":"{{{ModelTestData.Sha(File.ReadAllBytes(GoldenPath("template.zip")))}}}"},
                "mapping":{"url":"bundle:templates/tiny.package.mapping.json","sha256":"{{{ModelTestData.Sha(GoldenMappingBytes())}}}"},
                "tree_sha256":"{{{tree}}}"}}]{{{extra}}}}
            """;
        WriteManifest(_paths, "{\"format\":3,\"models\":[" + Entry("tiny.mlpackage", "coreml", ",\"macos_min\":\"14.0\"").Replace("htdemucs", "tiny")
            + "," + BuildEntry(",\"os\":\"windows\"") + "]}");
        var consent = new ModelConsentStore(_paths, new ManualClock());
        await consent.RecordAsync("test");
        using var store = new ModelStore(_paths, new ModelStoreOptions { Platform = PlatformKind.Windows, MacOSVersion = null, BundleRoot = bundle },
            consent: consent);

        await store.InstallAsync("tiny");

        string dir = Path.Combine(_paths.ModelsRoot, "tiny");
        Assert.Equal(tree, await TreeHash.ComputeAsync(Path.Combine(dir, "tiny.package")));
        Assert.True((await store.VerifyAsync("tiny")).Ok);
        Assert.False(Directory.Exists(Path.Combine(dir, "tiny.mlpackage")));
        Assert.True(Assert.Single(await store.ListAsync()).Installed);
    }
}
