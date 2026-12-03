#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Tests.Models;

public class ModelManifestTests
{
    private const string Sha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private static string ModelJson(string fileJson, string engine = "onnx", string id = "m1") =>
        $$"""
        {"id":"{{id}}","engine":"{{engine}}","sources":["drums","bass","other","vocals"],
          "samplerate":44100,"channels":2,"segment_samples":343980,"files":[{{fileJson}}]}
        """;

    private static string Manifest(string fileJson, string engine = "onnx", string id = "m1") =>
        "{\"format\":1,\"models\":[" + ModelJson(fileJson, engine, id) + "]}";

    private static string File_(string name = "w.onnx", string url = "https://example.com/w.onnx", string? sha = Sha, string size = "10") =>
        "{\"name\":\"" + name + "\",\"url\":\"" + url + "\"" + (sha is null ? "" : ",\"sha256\":\"" + sha + "\"") + ",\"size\":" + size + "}";

    [Fact]
    public void The_contract_example_is_accepted()
    {
        var m = ModelManifestParser.Parse(Manifest(File_()));
        var e = Assert.Single(m.Models);
        Assert.Equal("m1", e.Id);
        Assert.Equal(343980, e.SegmentSamples);
        Assert.Equal(new[] { "drums", "bass", "other", "vocals" }, e.Sources);
        var f = Assert.Single(e.Files);
        Assert.Equal("w.onnx", f.Name);
        Assert.Equal(10, f.Size);
    }

    [Fact]
    public void A_python_model_needs_no_files_and_a_file_url_and_loopback_http_are_accepted()
    {
        var python = ModelManifestParser.Parse("""
            {"format":1,"models":[{"id":"htdemucs","engine":"python","sources":["a"],"samplerate":44100,"channels":2,"segment_samples":343980}]}
            """);
        Assert.Empty(python.Models[0].Files);
        ModelManifestParser.Parse(Manifest(File_(url: "file:///tmp/w.onnx")));
        ModelManifestParser.Parse(Manifest(File_(url: "http://127.0.0.1:9/w.onnx")));
    }

    [Fact]
    public void An_uppercase_hash_is_stored_lowercase()
    {
        var m = ModelManifestParser.Parse(Manifest(File_(sha: Sha.ToUpperInvariant())));
        Assert.Equal(Sha, m.Models[0].Files[0].Sha256);
    }

    [Theory]
    [InlineData("missing hash", null, "w.onnx", "https://example.com/w")]
    [InlineData("short hash", "abc123", "w.onnx", "https://example.com/w")]
    [InlineData("long hash", "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0", "w.onnx", "https://example.com/w")]
    [InlineData("non-hex hash", "zz23456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", "w.onnx", "https://example.com/w")]
    [InlineData("name with a slash", Sha, "sub/w.onnx", "https://example.com/w")]
    [InlineData("name with a backslash", Sha, "sub\\\\w.onnx", "https://example.com/w")]
    [InlineData("name with dot dot", Sha, "..", "https://example.com/w")]
    [InlineData("name that climbs", Sha, "a..b", "https://example.com/w")]
    [InlineData("name with a drive colon", Sha, "c:w.onnx", "https://example.com/w")]
    [InlineData("name that is a temp file", Sha, "w.onnx.part", "https://example.com/w")]
    [InlineData("plain http to a remote host", Sha, "w.onnx", "http://example.com/w")]
    [InlineData("ftp url", Sha, "w.onnx", "ftp://example.com/w")]
    [InlineData("relative url", Sha, "w.onnx", "weights/w.onnx")]
    public void A_bad_file_entry_is_rejected(string why, string? sha, string name, string url)
    {
        var ex = Assert.Throws<ModelManifestException>(() => ModelManifestParser.Parse(Manifest(File_(name, url, sha))));
        Assert.False(string.IsNullOrWhiteSpace(ex.Message), why);
    }

    [Fact]
    public void A_negative_size_is_rejected() =>
        Assert.Throws<ModelManifestException>(() => ModelManifestParser.Parse(Manifest(File_(size: "-1"))));

    [Fact]
    public void A_non_python_model_without_files_is_rejected()
    {
        var ex = Assert.Throws<ModelManifestException>(() => ModelManifestParser.Parse(Manifest("")));
        Assert.Contains("no files", ex.Message);
    }

    [Theory]
    [InlineData("../evil")]
    [InlineData("a/b")]
    [InlineData(".hidden")]
    [InlineData("manifest.json")]
    [InlineData("has space")]
    public void An_unsafe_model_id_is_rejected(string id) =>
        Assert.Throws<ModelManifestException>(() => ModelManifestParser.Parse(Manifest(File_(), id: id)));

    [Fact]
    public void Duplicate_ids_and_duplicate_file_names_are_rejected()
    {
        string twice = "{\"format\":1,\"models\":[" + ModelJson(File_()) + "," + ModelJson(File_()) + "]}";
        Assert.Throws<ModelManifestException>(() => ModelManifestParser.Parse(twice));
        Assert.Throws<ModelManifestException>(() => ModelManifestParser.Parse(Manifest(File_("A.onnx") + "," + File_("a.onnx"))));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"models\":[]}")]
    [InlineData("{\"format\":4,\"models\":[]}")]
    [InlineData("{\"format\":0,\"models\":[]}")]
    [InlineData("{\"format\":1}")]
    [InlineData("{\"format\":1,\"models\":[{\"id\":\"x\",\"engine\":\"python\",\"sources\":[],\"samplerate\":44100,\"channels\":2,\"segment_samples\":1}]}")]
    [InlineData("{\"format\":1,\"models\":[{\"id\":\"x\",\"engine\":\"python\",\"sources\":[\"a\"],\"samplerate\":0,\"channels\":2,\"segment_samples\":1}]}")]
    public void A_malformed_manifest_is_rejected(string json) =>
        Assert.Throws<ModelManifestException>(() => ModelManifestParser.Parse(json));

    [Fact]
    public void The_default_manifest_round_trips_with_a_built_coreml_htdemucs_entry_per_macOS()
    {
        var def = DefaultManifest.Create(PlatformKind.MacOS);
        var back = ModelManifestParser.Parse(ModelManifestParser.ToJson(def));
        Assert.Equal(ModelManifest.BuildFormat, back.Format);
        Assert.Equal(ModelManifestParser.ToJson(def), ModelManifestParser.ToJson(back));
        Assert.Equal(2, back.Models.Count);
        foreach (var e in back.Models)
        {
            Assert.Equal(("htdemucs", "coreml", 343980), (e.Id, e.Engine, e.SegmentSamples));
            var build = Assert.Single(e.Files).Build!;
            Assert.Equal(DefaultManifest.HtdemucsCheckpoint, build.Checkpoint);
            Assert.True(build.Template.IsBundled && build.Mapping.IsBundled);
            Assert.Equal("955717e8-8726e21a.th", build.CheckpointFileName);
        }
        Assert.Equal("htdemucs.net.mlpackage", back.ForSystem(PlatformKind.MacOS, new Version(15, 1)).Models[0].Files[0].Name);
        Assert.Equal("htdemucs.macos14.net.mlpackage", back.ForSystem(PlatformKind.MacOS, new Version(14, 2)).Models[0].Files[0].Name);
    }
}
