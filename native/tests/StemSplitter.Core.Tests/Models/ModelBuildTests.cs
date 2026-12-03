#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text.Json;
using System.Text.Json.Nodes;
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;
using static StemSplitter.Core.Tests.Models.ModelTestData;
using static StemSplitter.Core.Tests.Models.TemplateFillerTests;

namespace StemSplitter.Core.Tests.Models;

/// <summary>The manifest's <c>build</c> entry (format 2): every input pinned, <c>bundle:</c> only for the template and mapping.</summary>
public class ModelBuildManifestTests
{
    private const string Sha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private static JsonObject Manifest() => JsonNode.Parse($$$"""
        {"format":2,"models":[{"id":"htdemucs","engine":"coreml","sources":["drums","bass","other","vocals"],
          "samplerate":44100,"channels":2,"segment_samples":343980,"files":[{"name":"htdemucs.net.mlpackage","build":{
            "checkpoint":{"url":"https://dl.fbaipublicfiles.com/demucs/hybrid_transformer/955717e8-8726e21a.th","sha256":"{{{Sha}}}","size":84141911},
            "template":{"url":"bundle:templates/htdemucs.net.mlpackage.zip","sha256":"{{{Sha}}}","size":3121805},
            "mapping":{"url":"bundle:templates/htdemucs.net.mlpackage.mapping.json","sha256":"{{{Sha}}}"},
            "tree_sha256":"{{{Sha}}}"}}]}]}
        """)!.AsObject();

    private static JsonObject Build(JsonObject m) => m["models"]![0]!["files"]![0]!["build"]!.AsObject();

    [Fact]
    public void A_build_entry_reads_and_round_trips()
    {
        var parsed = ModelManifestParser.Parse(Manifest().ToJsonString());
        var file = Assert.Single(parsed.Models[0].Files);

        Assert.True(file.IsBuilt && file.IsDirectory);
        Assert.Equal("955717e8-8726e21a.th", file.Build!.CheckpointFileName);
        Assert.Equal("templates/htdemucs.net.mlpackage.zip", file.Build.Template.BundlePath);
        Assert.Equal(0, file.Build.Mapping.Size);
        Assert.Equal(Sha, file.Sha256); // a built entry's hash is the finished model's tree hash
        string json = ModelManifestParser.ToJson(parsed);
        Assert.Equal(json, ModelManifestParser.ToJson(ModelManifestParser.Parse(json)));
        Assert.DoesNotContain("\"url\": \"\"", json);
    }

    public static TheoryData<string, Action<JsonObject>> Rejected => new()
    {
        { "needs manifest format 2", m => m["format"] = 1 },
        { "both \"build\" and \"url\"", m => m["models"]![0]!["files"]![0]!["url"] = "https://example.com/x.zip" },
        { "both \"build\" and \"unpack\"", m => m["models"]![0]!["files"]![0]!["unpack"] = "zip" },
        { "no \"checkpoint\"", m => Build(m).Remove("checkpoint") },
        { "no \"mapping\"", m => Build(m).Remove("mapping") },
        { "checkpoint of the file", m => Build(m)["checkpoint"]!["sha256"] = "abc" },
        { "template of the file", m => Build(m)["template"]!.AsObject().Remove("sha256") },
        { "mapping of the file", m => Build(m)["mapping"]!["sha256"] = Sha[..63] + "g" },
        { "tree_sha256", m => Build(m)["tree_sha256"] = "" },
        { "tree_sha256 of exactly 64", m => Build(m)["tree_sha256"] = Sha + "0" },
        { "needs its size", m => Build(m)["checkpoint"]!.AsObject().Remove("size") },
        { "never shipped in the app", m => Build(m)["checkpoint"]!["url"] = "bundle:weights/955717e8-8726e21a.th" },
        { "not a plain path inside the app bundle", m => Build(m)["template"]!["url"] = "bundle:../../../etc/x.zip" },
        { "not a plain path inside the app bundle", m => Build(m)["mapping"]!["url"] = "bundle:/etc/x.json" },
        { "not a plain path inside the app bundle", m => Build(m)["mapping"]!["url"] = "bundle:" },
        { "not file:// or https://", m => Build(m)["checkpoint"]!["url"] = "http://dl.fbaipublicfiles.com/x.th" },
        { "not file:// or https://", m => Build(m)["template"]!["url"] = "ftp://example.com/t.zip" },
        { "does not end in a plain file name", m => Build(m)["checkpoint"]!["url"] = "https://example.com/" },
    };

    [Theory]
    [MemberData(nameof(Rejected))]
    public void A_build_entry_breaking_a_rule_is_rejected_before_anything_is_fetched(string expected, Action<JsonObject> breakIt)
    {
        var m = Manifest();
        breakIt(m);
        var ex = Assert.Throws<ModelManifestException>(() => ModelManifestParser.Parse(m.ToJsonString()));
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public void Template_and_mapping_may_also_come_from_https_or_a_file()
    {
        var m = Manifest();
        Build(m)["template"]!["url"] = "https://www.iadev.net/stem-splitter/templates/t.zip";
        Build(m)["mapping"]!["url"] = "file:///tmp/m.json";
        Assert.False(ModelManifestParser.Parse(m.ToJsonString()).Models[0].Files[0].Build!.Template.IsBundled);
    }

    [Theory]
    [InlineData("/Applications/Stem Splitter.app/Contents/MacOS", "/Applications/Stem Splitter.app/Contents/Resources")]
    [InlineData("/Users/x/.local/share/stem-splitter-cli", "/Users/x/.local/share/stem-splitter-cli")]
    [InlineData("/Users/x/git/stem-splitter/native/artifacts/cli", "/Users/x/git/stem-splitter/native/artifacts/cli")] // install-cli.sh: templates/ next to the program
    [InlineData("/opt/MacOS", "/opt/MacOS")]
    public void Bundle_files_live_in_the_app_bundles_resources(string baseDirectory, string expected)
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux()) return; // the cases are Unix paths
        Assert.Equal(expected, ModelStoreOptions.DefaultBundleRoot(baseDirectory));
    }
}

/// <summary>The consent record (the Consent contract): an explicit yes with a UTC timestamp, once per data root.</summary>
public class ModelConsentTests : IDisposable
{
    private readonly ModelTestPaths _paths = new();
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 12, 2, 21, 30, 15, 250, TimeSpan.FromHours(-5)));

    public void Dispose() => _paths.Dispose();

    [Fact]
    public async Task A_recorded_yes_is_saved_in_utc_and_read_back()
    {
        var store = new ModelConsentStore(_paths, _clock);
        Assert.Null(await store.GetAsync());

        await store.RecordAsync("https://dl.fbaipublicfiles.com/demucs/hybrid_transformer/955717e8-8726e21a.th");

        var again = await new ModelConsentStore(_paths, new ManualClock()).GetAsync();
        Assert.NotNull(again);
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 2, 30, 15, 250, TimeSpan.Zero), again.AcceptedUtc);
        Assert.Equal(TimeSpan.Zero, again.AcceptedUtc.Offset);
        Assert.Equal(ModelConsentStore.CurrentVersion, again.Version);
        Assert.Contains("\"accepted_utc\": \"2026-12-03T02:30:15.250Z\"", File.ReadAllText(Path.Combine(_paths.DataRoot, "model-consent.json")));
    }

    [Fact]
    public async Task Revoking_forgets_the_answer()
    {
        var store = new ModelConsentStore(_paths, _clock);
        await store.RecordAsync("x");
        Assert.True(await store.RevokeAsync());
        Assert.False(await store.HasConsentAsync());
        Assert.False(await store.RevokeAsync());
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"source\":\"x\",\"version\":1}")]
    [InlineData("{\"accepted_utc\":\"2026-12-03T02:30:15Z\",\"source\":\"x\",\"version\":0}")]
    [InlineData("{\"accepted_utc\":\"yesterday\",\"source\":\"x\",\"version\":1}")]
    public async Task An_unreadable_or_older_record_counts_as_no_answer(string json)
    {
        Directory.CreateDirectory(_paths.DataRoot);
        File.WriteAllText(Path.Combine(_paths.DataRoot, ModelConsentStore.FileName), json);
        Assert.Null(await new ModelConsentStore(_paths, _clock).GetAsync());
    }
}

/// <summary>
/// The store's install flow for a <c>build</c> entry, on the golden template: consent first, checkpoint download with
/// resume, every input verified, fill into staging, tree hash, move into place.
/// </summary>
[Collection("http-fixture")]
public class ModelBuildStoreTests : IDisposable
{
    private const string Id = "tiny";
    private const string Package = "tiny.package";
    private readonly ModelTestPaths _paths = new();
    private readonly ManualClock _clock = new();
    private readonly string _bundle;
    private readonly byte[] _checkpoint = File.ReadAllBytes(GoldenPath("checkpoint.th"));
    private readonly string _tree;

    public ModelBuildStoreTests()
    {
        _bundle = Path.Combine(_paths.Scratch, "Resources");
        Directory.CreateDirectory(Path.Combine(_bundle, "templates"));
        File.Copy(GoldenPath("template.zip"), Path.Combine(_bundle, "templates", Package + ".zip"));
        File.Copy(GoldenPath("mapping.json"), Path.Combine(_bundle, "templates", Package + ".mapping.json"));
        using var expected = GoldenFiles.Json("model-template", "expected.json");
        _tree = expected.RootElement.GetProperty("tree_sha256").GetString()!;
    }

    public void Dispose() => _paths.Dispose();

    private ModelConsentStore Consent => new(_paths, _clock);

    private ModelStore Store(bool keep = false, string? bundle = "default") => new(_paths,
        new ModelStoreOptions { BundleRoot = bundle == "default" ? _bundle : bundle, KeepCheckpoint = keep }, consent: Consent);

    private void Manifest(string checkpointUrl, string? tree = null, string? templateSha = null, string templateUrl = "bundle:templates/tiny.package.zip")
    {
        byte[] template = File.ReadAllBytes(GoldenPath("template.zip"));
        byte[] mapping = File.ReadAllBytes(GoldenPath("mapping.json"));
        WriteManifest(_paths, $$$"""
            {"format":2,"models":[{"id":"{{{Id}}}","engine":"coreml","sources":["a","b"],"samplerate":44100,"channels":2,"segment_samples":1000,
              "files":[{"name":"{{{Package}}}","build":{
                "checkpoint":{"url":"{{{checkpointUrl}}}","sha256":"{{{Sha(_checkpoint)}}}","size":{{{_checkpoint.Length}}}},
                "template":{"url":"{{{templateUrl}}}","sha256":"{{{templateSha ?? Sha(template)}}}","size":{{{template.Length}}}},
                "mapping":{"url":"bundle:templates/tiny.package.mapping.json","sha256":"{{{Sha(mapping)}}}"},
                "tree_sha256":"{{{tree ?? _tree}}}"}}]}]}
            """);
    }

    private string CheckpointFile(string name = "checkpoint.th")
    {
        string path = Path.Combine(_paths.Scratch, name);
        File.WriteAllBytes(path, _checkpoint);
        return path;
    }

    private string ModelDir => Path.Combine(_paths.ModelsRoot, Id);
    private string Archives => Path.Combine(_paths.DataRoot, "model-archives");

    [Fact]
    public async Task Without_recorded_consent_nothing_is_fetched_and_the_store_says_why()
    {
        using var server = new HttpBlobServer(_checkpoint);
        Manifest(server.Url);
        using var store = Store();

        var ex = await Assert.ThrowsAsync<ModelStoreException>(() => store.InstallAsync(Id));

        Assert.Equal(ModelStoreErrorKind.ConsentRequired, ex.Kind);
        Assert.Contains("127.0.0.1", ex.Message);
        Assert.Empty(server.RangesSeen); // not one request
        Assert.False(Directory.Exists(Archives));
        var status = Assert.Single(await store.ListAsync());
        Assert.True(status.BuildsFromCheckpoint);
        Assert.False(status.Installed);
    }

    [Fact]
    public async Task With_consent_the_model_is_built_checked_and_put_in_place_and_the_checkpoint_deleted()
    {
        await Consent.RecordAsync("test");
        Manifest(FileUrl(CheckpointFile()));
        using var store = Store();
        var reports = new List<ModelInstallProgress>();

        await store.InstallAsync(Id, new Collect(reports));

        string package = Path.Combine(ModelDir, Package);
        Assert.Equal(_tree, (await File.ReadAllTextAsync(Path.Combine(ModelDir, Package + ".tree.sha256"))).Trim());
        Assert.Equal(_tree, await TreeHash.ComputeAsync(package));
        Assert.True(Assert.Single(await store.ListAsync()).Installed);
        Assert.True((await store.VerifyAsync(Id)).Ok);
        Assert.False(File.Exists(Path.Combine(Archives, "checkpoint.th")));
        Assert.Empty(Directory.GetDirectories(ModelDir, ".build-*"));
        foreach (var stage in new[] { ModelInstallStage.Downloading, ModelInstallStage.Verifying, ModelInstallStage.Building, ModelInstallStage.Finishing })
            Assert.Contains(reports, r => r.Stage == stage);

        // Installed models are not rebuilt.
        await store.InstallAsync(Id);
        Assert.False(File.Exists(Path.Combine(Archives, "checkpoint.th")));
    }

    [Fact]
    public async Task KeepCheckpoint_leaves_the_download_for_a_rebuild()
    {
        await Consent.RecordAsync("test");
        Manifest(FileUrl(CheckpointFile()));
        using var store = Store(keep: true);
        await store.InstallAsync(Id);
        Assert.Equal(_checkpoint, File.ReadAllBytes(Path.Combine(Archives, "checkpoint.th")));
    }

    [Fact]
    public async Task An_interrupted_checkpoint_download_resumes()
    {
        await Consent.RecordAsync("test");
        using var server = new HttpBlobServer(_checkpoint) { CutAfterBytes = 300 };
        Manifest(server.Url);
        using var store = Store();

        var first = await Assert.ThrowsAsync<ModelStoreException>(() => store.InstallAsync(Id));
        Assert.Equal(ModelStoreErrorKind.Network, first.Kind);
        var status = Assert.Single(await store.ListAsync());
        Assert.InRange(status.PartialBytes, 0, 300); // whatever arrived before the cut waits in the .part file

        await store.InstallAsync(Id);

        Assert.Equal(status.PartialBytes > 0 ? $"bytes={status.PartialBytes}-" : "", server.RangesSeen[^1]);
        Assert.True(Assert.Single(await store.ListAsync()).Installed);
    }

    [Fact]
    public async Task A_checkpoint_whose_hash_differs_is_discarded()
    {
        await Consent.RecordAsync("test");
        byte[] wrong = (byte[])_checkpoint.Clone();
        wrong[100] ^= 0xFF;
        string path = Path.Combine(_paths.Scratch, "checkpoint.th");
        File.WriteAllBytes(path, wrong);
        Manifest(FileUrl(path));
        using var store = Store();

        var ex = await Assert.ThrowsAsync<ModelStoreException>(() => store.InstallAsync(Id));

        Assert.Equal(ModelStoreErrorKind.HashMismatch, ex.Kind);
        Assert.Empty(Directory.EnumerateFiles(Archives));
    }

    [Fact]
    public async Task A_checkpoint_that_has_gone_from_its_server_says_so()
    {
        await Consent.RecordAsync("test");
        using var server = new HttpBlobServer(_checkpoint) { NotFound = true };
        Manifest(server.Url);
        using var store = Store();

        var ex = await Assert.ThrowsAsync<ModelStoreException>(() => store.InstallAsync(Id));
        Assert.Equal(ModelStoreErrorKind.SourceGone, ex.Kind);
        Assert.Contains("no longer at 127.0.0.1", ex.Message);
    }

    // D9: the delivery failure paths over a real loopback server (the fast lane needs no outside network).

    private void AssertNothingInstalled()
    {
        Assert.False(Directory.Exists(Path.Combine(ModelDir, Package)));
        Assert.False(File.Exists(Path.Combine(ModelDir, Package + ".tree.sha256")));
        Assert.Empty(Directory.GetDirectories(ModelDir, ".build-*"));
        Assert.False(File.Exists(Path.Combine(Archives, "checkpoint.th")));
    }

    [Fact]
    public async Task A_download_cut_twice_resumes_each_time_from_what_arrived_and_the_built_model_is_right()
    {
        await Consent.RecordAsync("test");
        using var server = new HttpBlobServer(_checkpoint) { CutAfterBytes = 300 };
        Manifest(server.Url);
        using var store = Store();

        Assert.Equal(ModelStoreErrorKind.Network, (await Assert.ThrowsAsync<ModelStoreException>(() => store.InstallAsync(Id))).Kind);
        long afterFirst = Assert.Single(await store.ListAsync()).PartialBytes;
        server.CutAfterBytes = 300;
        Assert.Equal(ModelStoreErrorKind.Network, (await Assert.ThrowsAsync<ModelStoreException>(() => store.InstallAsync(Id))).Kind);
        long afterSecond = Assert.Single(await store.ListAsync()).PartialBytes;
        Assert.True(afterSecond > afterFirst, $"the second run kept going: {afterFirst} then {afterSecond} bytes");
        AssertNothingInstalled();

        await store.InstallAsync(Id);

        Assert.Equal($"bytes={afterSecond}-", server.RangesSeen[^1]);
        Assert.Equal(_tree, await TreeHash.ComputeAsync(Path.Combine(ModelDir, Package)));
        Assert.True((await store.VerifyAsync(Id)).Ok);
    }

    [Fact]
    public async Task A_server_that_stops_honouring_ranges_after_a_cut_costs_a_fresh_download_not_a_failure()
    {
        await Consent.RecordAsync("test");
        using var server = new HttpBlobServer(_checkpoint) { CutAfterBytes = 300 };
        Manifest(server.Url);
        using var store = Store();
        await Assert.ThrowsAsync<ModelStoreException>(() => store.InstallAsync(Id));
        server.IgnoreRange = true;

        await store.InstallAsync(Id);

        Assert.Equal(_tree, await TreeHash.ComputeAsync(Path.Combine(ModelDir, Package)));
    }

    [Fact]
    public async Task A_wrong_checkpoint_over_http_is_thrown_away_fails_safely_and_a_good_one_then_installs()
    {
        await Consent.RecordAsync("test");
        byte[] wrong = (byte[])_checkpoint.Clone();
        wrong[100] ^= 0xFF;
        using var server = new HttpBlobServer(wrong);
        Manifest(server.Url);
        using var store = Store();

        var ex = await Assert.ThrowsAsync<ModelStoreException>(() => store.InstallAsync(Id));

        Assert.Equal(ModelStoreErrorKind.HashMismatch, ex.Kind);
        Assert.Contains("does not match its SHA-256", ex.Message);
        Assert.Empty(Directory.EnumerateFiles(Archives)); // no .part and no checkpoint left to be trusted next time
        AssertNothingInstalled();
        var status = Assert.Single(await store.ListAsync());
        Assert.False(status.Installed);
        Assert.Equal(0, status.PartialBytes);

        // The same Mac, a good server: the earlier failure left nothing behind that gets in the way.
        using var good = new HttpBlobServer(_checkpoint);
        Manifest(good.Url);
        await store.InstallAsync(Id);
        Assert.True(Assert.Single(await store.ListAsync()).Installed);
    }

    [Theory]
    [InlineData(404)]
    [InlineData(403)] // Meta's server answers 403 for a file it does not have
    [InlineData(410)]
    public async Task A_checkpoint_the_server_no_longer_has_says_source_gone_and_installs_nothing(int status)
    {
        await Consent.RecordAsync("test");
        using var server = new HttpBlobServer(_checkpoint) { NotFound = true, NotFoundStatus = status };
        Manifest(server.Url);
        using var store = Store();

        var ex = await Assert.ThrowsAsync<ModelStoreException>(() => store.InstallAsync(Id));

        Assert.Equal(ModelStoreErrorKind.SourceGone, ex.Kind);
        Assert.Contains("no longer at 127.0.0.1", ex.Message);
        AssertNothingInstalled();
        Assert.Equal(0, Assert.Single(await store.ListAsync()).PartialBytes);
    }

    [Fact]
    public async Task A_built_model_with_another_tree_hash_is_not_installed()
    {
        await Consent.RecordAsync("test");
        Manifest(FileUrl(CheckpointFile()), tree: new string('a', 64));
        using var store = Store(keep: true);

        var ex = await Assert.ThrowsAsync<ModelStoreException>(() => store.InstallAsync(Id));

        Assert.Equal(ModelStoreErrorKind.HashMismatch, ex.Kind);
        Assert.False(Directory.Exists(Path.Combine(ModelDir, Package)));
        Assert.False(File.Exists(Path.Combine(ModelDir, Package + ".tree.sha256")));
        Assert.Empty(Directory.GetDirectories(ModelDir, ".build-*"));
    }

    [Fact]
    public async Task A_template_whose_hash_differs_from_the_manifest_is_refused()
    {
        await Consent.RecordAsync("test");
        Manifest(FileUrl(CheckpointFile()), templateSha: new string('b', 64));
        using var store = Store();
        var ex = await Assert.ThrowsAsync<ModelStoreException>(() => store.InstallAsync(Id));
        Assert.Equal(ModelStoreErrorKind.HashMismatch, ex.Kind);
        Assert.Contains("model template", ex.Message);
    }

    [Fact]
    public async Task A_missing_bundled_template_or_no_bundle_at_all_reports_TemplateMissing()
    {
        await Consent.RecordAsync("test");
        Manifest(FileUrl(CheckpointFile()), templateUrl: "bundle:templates/absent.zip");
        using (var store = Store())
            Assert.Equal(ModelStoreErrorKind.TemplateMissing, (await Assert.ThrowsAsync<ModelStoreException>(() => store.InstallAsync(Id))).Kind);

        Manifest(FileUrl(CheckpointFile()));
        using (var store = Store(bundle: null))
        {
            var ex = await Assert.ThrowsAsync<ModelStoreException>(() => store.InstallAsync(Id));
            Assert.Equal(ModelStoreErrorKind.TemplateMissing, ex.Kind);
            Assert.Contains("no bundled files", ex.Message);
        }
    }

    [Fact]
    public void A_bundle_path_never_resolves_outside_the_bundle_root()
    {
        using var store = Store();
        Assert.Equal(Path.Combine(_bundle, "templates", "a.zip"), store.ResolveBundlePath("templates/a.zip"));
        Assert.Throws<ModelStoreException>(() => store.ResolveBundlePath("../outside.zip"));
        Assert.Throws<ModelStoreException>(() => store.ResolveBundlePath("templates/../../outside.zip"));
        using var none = Store(bundle: null);
        Assert.Null(none.ResolveBundlePath("templates/a.zip"));
    }

    private sealed class Collect(List<ModelInstallProgress> into) : IProgress<ModelInstallProgress>
    {
        public void Report(ModelInstallProgress value) { lock (into) into.Add(value); }
    }
}
