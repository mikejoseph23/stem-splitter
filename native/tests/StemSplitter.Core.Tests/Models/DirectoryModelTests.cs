#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.IO.Compression;
using StemSplitter.Core.Models;
using static StemSplitter.Core.Tests.Models.ModelTestData;

namespace StemSplitter.Core.Tests.Models;

public class DirectoryModelTests : IDisposable
{
    private const string Dir = "m.mlpackage";
    private readonly ModelTestPaths _paths = new();

    public void Dispose() => _paths.Dispose();

    private static byte[] Zip(params (string Name, byte[]? Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var e = zip.CreateEntry(name);
                if (content is null) continue;
                using var s = e.Open();
                s.Write(content);
            }
        }
        return ms.ToArray();
    }

    private static byte[] GoodZip() => Zip(
        ($"{Dir}/Manifest.json", "{\"v\":1}"u8.ToArray()),
        ($"{Dir}/Data/com.apple/weights.bin", Bytes(300_000)),
        ($"{Dir}/Data/a.txt", "aa"u8.ToArray()));

    private string Install(byte[] archive, string? sha = null)
    {
        string src = Path.Combine(_paths.Scratch, "model.zip");
        File.WriteAllBytes(src, archive);
        string json = $$"""
            {"format":1,"models":[{"id":"native","engine":"coreml","sources":["a","b"],"samplerate":44100,"channels":2,"segment_samples":343980,
              "files":[{"name":"{{Dir}}","url":"{{FileUrl(src)}}","sha256":"{{sha ?? Sha(archive)}}","size":{{archive.Length}},"unpack":"zip"}]}]}
            """;
        WriteManifest(_paths, json);
        return Path.Combine(_paths.ModelsRoot, "native");
    }

    [Fact]
    public async Task The_tree_hash_matches_what_the_export_script_computes()
    {
        // Built by hand, then hashed with sha256() from scripts/export_native_model.py on the same tree.
        // The order matters: a/b.bin sorts before a.txt (Python orders path components, not the joined string).
        string root = Path.Combine(_paths.Scratch, "tree");
        foreach (var (rel, text) in new[] { ("a/b.bin", "bb"), ("a.txt", "aa"), ("Z.txt", "zz"), ("m/n/o.bin", "oo"), ("_u.txt", "dd") })
        {
            string path = Path.Combine(root, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        Directory.CreateDirectory(Path.Combine(root, "empty-folder"));

        Assert.Equal("deaafabae483ea6fe4165632bcfe80c1f344c76b0ea96f6072fa982099bf829d", await TreeHash.ComputeAsync(root));
    }

    [Fact]
    public void The_unpack_field_is_read_written_and_validated()
    {
        const string Sha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        string Json(string unpack) => $$"""
            {"format":1,"models":[{"id":"n","engine":"coreml","sources":["a"],"samplerate":44100,"channels":2,"segment_samples":1,
              "files":[{"name":"m.mlpackage","url":"https://e.com/m.zip","sha256":"{{Sha}}","size":5{{unpack}}}]}]}
            """;

        var f = ModelManifestParser.Parse(Json(",\"unpack\":\"zip\"")).Models[0].Files[0];
        Assert.Equal("zip", f.Unpack);
        Assert.True(f.IsDirectory);
        Assert.Equal("m.mlpackage.tree.sha256", f.TreeHashFileName);
        Assert.Equal("zip", ModelManifestParser.Parse(ModelManifestParser.ToJson(ModelManifestParser.Parse(Json(",\"unpack\":\"zip\"")))).Models[0].Files[0].Unpack);
        Assert.False(ModelManifestParser.Parse(Json("")).Models[0].Files[0].IsDirectory);
        Assert.Throws<ModelManifestException>(() => ModelManifestParser.Parse(Json(",\"unpack\":\"tar\"")));
        Assert.Throws<ModelManifestException>(() => ModelManifestParser.Parse(Json(",\"unpack\":true")));
    }

    [Fact]
    public void A_file_named_like_the_tree_hash_file_is_rejected()
    {
        const string Sha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        string json = $$"""
            {"format":1,"models":[{"id":"n","engine":"coreml","sources":["a"],"samplerate":44100,"channels":2,"segment_samples":1,"files":[
              {"name":"m.mlpackage","url":"https://e.com/m.zip","sha256":"{{Sha}}","unpack":"zip"},
              {"name":"m.mlpackage.tree.sha256","url":"https://e.com/x","sha256":"{{Sha}}"}]}]}
            """;
        Assert.Throws<ModelManifestException>(() => ModelManifestParser.Parse(json));
    }

    [Fact]
    public async Task An_unpack_install_extracts_the_directory_writes_the_tree_hash_and_deletes_the_archive()
    {
        string model = Install(GoodZip());
        using var store = new ModelStore(_paths);
        Assert.False(Assert.Single(await store.ListAsync()).Installed);

        await store.InstallAsync("native");

        string dir = Path.Combine(model, Dir);
        Assert.Equal("aa", File.ReadAllText(Path.Combine(dir, "Data", "a.txt")));
        Assert.Equal(300_000, new FileInfo(Path.Combine(dir, "Data", "com.apple", "weights.bin")).Length);
        string saved = File.ReadAllText(Path.Combine(model, Dir + ".tree.sha256")).Trim();
        Assert.Equal(await TreeHash.ComputeAsync(dir), saved);
        Assert.Equal(new[] { Dir, Dir + ".tree.sha256" }, Directory.GetFileSystemEntries(model).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal));
        Assert.True(Assert.Single(await store.ListAsync()).Installed);
        Assert.True((await store.VerifyAsync("native")).Ok);
    }

    [Fact]
    public async Task An_archive_holding_the_contents_directly_unpacks_into_the_named_directory()
    {
        string model = Install(Zip(("Manifest.json", "{}"u8.ToArray()), ("Data/w.bin", Bytes(1000))));
        using var store = new ModelStore(_paths);

        await store.InstallAsync("native");

        Assert.True(File.Exists(Path.Combine(model, Dir, "Manifest.json")));
        Assert.True(File.Exists(Path.Combine(model, Dir, "Data", "w.bin")));
        Assert.True((await store.VerifyAsync("native")).Ok);
    }

    [Fact]
    public async Task The_archive_is_verified_before_it_is_unpacked()
    {
        string model = Install(GoodZip(), sha: Sha(Bytes(10)));
        using var store = new ModelStore(_paths);

        var ex = await Assert.ThrowsAsync<ModelStoreException>(() => store.InstallAsync("native"));

        Assert.Contains("SHA-256", ex.Message);
        Assert.Empty(Directory.GetFileSystemEntries(model));
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("m.mlpackage/../../evil.txt")]
    [InlineData("a/b/../../../evil.txt")]
    [InlineData("/tmp/evil.txt")]
    [InlineData("..\\evil.txt")]
    [InlineData("C:/evil.txt")]
    public async Task A_zip_slip_entry_rejects_the_whole_archive_and_writes_nothing(string evil)
    {
        string model = Install(Zip(($"{Dir}/Manifest.json", "{}"u8.ToArray()), (evil, "pwned"u8.ToArray())));
        using var store = new ModelStore(_paths);

        var ex = await Assert.ThrowsAsync<ModelStoreException>(() => store.InstallAsync("native"));

        Assert.Contains("outside", ex.Message);
        Assert.Empty(Directory.GetFileSystemEntries(model));                       // no directory, no hash, no staging, no .part
        Assert.False(File.Exists(Path.Combine(_paths.ModelsRoot, "evil.txt")));
        Assert.False(File.Exists(Path.Combine(_paths.DataRoot, "evil.txt")));
        Assert.False(Assert.Single(await store.ListAsync()).Installed);
    }

    [Fact]
    public async Task An_archive_that_is_not_a_zip_or_holds_nothing_is_a_readable_failure_and_installs_nothing()
    {
        using var store = new ModelStore(_paths);

        string model = Install(Bytes(5000));
        var notZip = await Assert.ThrowsAsync<ModelStoreException>(() => store.InstallAsync("native"));
        Assert.Contains("zip", notZip.Message);
        Assert.Empty(Directory.GetFileSystemEntries(model));

        Install(Zip((Dir + "/", null)));
        var empty = await Assert.ThrowsAsync<ModelStoreException>(() => store.InstallAsync("native"));
        Assert.Contains("no files", empty.Message);
        Assert.Empty(Directory.GetFileSystemEntries(model));
    }

    [Fact]
    public async Task Verify_passes_a_good_directory_and_catches_a_changed_added_or_removed_file()
    {
        string model = Install(GoodZip());
        using var store = new ModelStore(_paths);
        await store.InstallAsync("native");
        Assert.True((await store.VerifyAsync("native")).Ok);

        string weights = Path.Combine(model, Dir, "Data", "com.apple", "weights.bin");
        byte[] original = File.ReadAllBytes(weights);
        var tampered = (byte[])original.Clone();
        tampered[100] ^= 0x01;
        File.WriteAllBytes(weights, tampered);
        var changed = await store.VerifyAsync("native");
        Assert.False(changed.Ok);
        Assert.Contains("changed", Assert.Single(changed.Problems));

        File.WriteAllBytes(weights, original);
        Assert.True((await store.VerifyAsync("native")).Ok);

        string extra = Path.Combine(model, Dir, "Data", "extra.bin");
        File.WriteAllText(extra, "x");
        Assert.False((await store.VerifyAsync("native")).Ok);
        File.Delete(extra);

        File.Delete(Path.Combine(model, Dir, "Data", "a.txt"));
        Assert.False((await store.VerifyAsync("native")).Ok);
    }

    [Fact]
    public async Task Verify_reports_a_missing_directory_or_a_missing_hash_file()
    {
        string model = Install(GoodZip());
        using var store = new ModelStore(_paths);
        await store.InstallAsync("native");

        File.Delete(Path.Combine(model, Dir + ".tree.sha256"));
        Assert.Contains("tree.sha256", Assert.Single((await store.VerifyAsync("native")).Problems));
        Assert.False(Assert.Single(await store.ListAsync()).Installed);

        Directory.Delete(Path.Combine(model, Dir), recursive: true);
        Assert.Contains("missing", Assert.Single((await store.VerifyAsync("native")).Problems));
    }

    [Fact]
    public async Task An_unfinished_unpack_is_redone_and_a_finished_one_is_left_alone()
    {
        string model = Install(GoodZip());
        using var store = new ModelStore(_paths);
        Directory.CreateDirectory(Path.Combine(model, Dir, "Data"));          // a directory with no hash file: an install that died
        File.WriteAllText(Path.Combine(model, Dir, "Data", "stale.bin"), "stale");
        Assert.False(Assert.Single(await store.ListAsync()).Installed);

        await store.InstallAsync("native");

        Assert.False(File.Exists(Path.Combine(model, Dir, "Data", "stale.bin")));
        Assert.True((await store.VerifyAsync("native")).Ok);

        File.Delete(Path.Combine(_paths.Scratch, "model.zip"));                // a second install must not need the source
        await store.InstallAsync("native");
        Assert.True(Assert.Single(await store.ListAsync()).Installed);
    }

    [Fact]
    public async Task Remove_deletes_the_directory_and_its_hash_file()
    {
        string model = Install(GoodZip());
        using var store = new ModelStore(_paths);
        await store.InstallAsync("native");

        Assert.True(await store.RemoveAsync("native"));
        Assert.False(Directory.Exists(model));
    }
}
