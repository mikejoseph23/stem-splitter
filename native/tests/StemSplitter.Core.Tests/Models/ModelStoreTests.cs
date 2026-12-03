#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;
using static StemSplitter.Core.Tests.Models.ModelTestData;

namespace StemSplitter.Core.Tests.Models;

/// <summary>The store against a file:// source. Nothing here opens a socket.</summary>
public class ModelStoreFileTests : IDisposable
{
    private readonly ModelTestPaths _paths = new();

    public void Dispose() => _paths.Dispose();

    private string Source(byte[] data)
    {
        string path = Path.Combine(_paths.Scratch, "weights.bin");
        File.WriteAllBytes(path, data);
        return path;
    }

    private ModelStore Store(string? manifestUrl = null) => new(_paths, new ModelStoreOptions(manifestUrl));

    [Fact]
    public async Task First_run_writes_the_default_manifest_with_the_built_coreml_entry_for_this_mac()
    {
        using var store = new ModelStore(_paths, new ModelStoreOptions { Platform = PlatformKind.MacOS, MacOSVersion = new Version(15, 2) });
        var result = await store.LoadManifestAsync();

        Assert.True(File.Exists(Path.Combine(_paths.ModelsRoot, "manifest.json")));
        var entry = Assert.Single(result.Manifest.Models);
        Assert.Equal(("htdemucs", "coreml"), (entry.Id, entry.Engine));
        Assert.Equal("htdemucs.net.mlpackage", Assert.Single(entry.Files).Name);

        var listed = Assert.Single(await store.ListAsync());
        Assert.False(listed.Installed); // set up on this computer from Meta's checkpoint, after consent
        Assert.True(listed.BuildsFromCheckpoint);
        Assert.Contains("not set up yet", listed.Reason);
    }

    [Fact]
    public async Task The_python_only_manifest_an_earlier_build_wrote_is_replaced_by_the_current_default()
    {
        WriteManifest(_paths, """
            {"format":1,"models":[{"id":"htdemucs","engine":"python","sources":["drums","bass","other","vocals"],"samplerate":44100,"channels":2,
              "segment_samples":343980,"files":[],"license_note":"Demucs weights: research use, no clear license grant. Not redistributed by this project."}]}
            """);
        using var store = new ModelStore(_paths, new ModelStoreOptions { Platform = PlatformKind.MacOS, MacOSVersion = new Version(14, 6) });

        var entry = Assert.Single((await store.LoadManifestAsync()).Manifest.Models);

        Assert.Equal("htdemucs.macos14.net.mlpackage", entry.Files[0].Name);
        Assert.Contains("\"build\"", File.ReadAllText(Path.Combine(_paths.ModelsRoot, "manifest.json")));
    }

    [Fact]
    public async Task A_python_manifest_someone_edited_is_kept()
    {
        WriteManifest(_paths, """
            {"format":1,"models":[{"id":"htdemucs","engine":"python","sources":["drums","bass","other","vocals"],"samplerate":44100,"channels":2,
              "segment_samples":343980,"files":[],"license_note":"mine"}]}
            """);
        using var store = Store();

        Assert.Equal("python", Assert.Single((await store.LoadManifestAsync()).Manifest.Models).Engine);
    }

    [Fact]
    public async Task An_existing_manifest_is_never_overwritten_by_the_default()
    {
        var data = Bytes(1000);
        WriteManifest(_paths, ManifestJson(FileUrl(Source(data)), data));
        using var store = Store();
        var result = await store.LoadManifestAsync();
        Assert.Equal("testmodel", Assert.Single(result.Manifest.Models).Id);
    }

    [Fact]
    public async Task Install_from_a_file_url_puts_a_verified_file_in_place_and_reports_progress()
    {
        var data = Bytes(3_000_000);
        WriteManifest(_paths, ManifestJson(FileUrl(Source(data)), data));
        using var store = Store();
        Assert.False(Assert.Single(await store.ListAsync()).Installed);

        var reports = new List<ModelInstallProgress>();
        await store.InstallAsync("testmodel", new SyncProgress(reports));

        string installed = Path.Combine(_paths.ModelsRoot, "testmodel", "weights.bin");
        Assert.Equal(data, File.ReadAllBytes(installed));
        Assert.Empty(Directory.GetFiles(Path.Combine(_paths.ModelsRoot, "testmodel"), "*.part"));
        Assert.True(Assert.Single(await store.ListAsync()).Installed);
        Assert.Contains(reports, r => r.FileBytes == data.Length);
        Assert.Contains(reports, r => r.Verifying);
        Assert.True((await store.VerifyAsync("testmodel")).Ok);
    }

    private sealed class SyncProgress(List<ModelInstallProgress> into) : IProgress<ModelInstallProgress>
    {
        public void Report(ModelInstallProgress value) => into.Add(value);
    }

    [Fact]
    public async Task A_hash_mismatch_leaves_nothing_installed()
    {
        var data = Bytes(5000);
        string wrong = Sha(Bytes(5000, seed: 99));
        WriteManifest(_paths, ManifestJson(FileUrl(Source(data)), data, sha: wrong));
        using var store = Store();

        var ex = await Assert.ThrowsAsync<ModelStoreException>(() => store.InstallAsync("testmodel"));

        Assert.Contains("SHA-256", ex.Message);
        string dir = Path.Combine(_paths.ModelsRoot, "testmodel");
        Assert.Empty(Directory.GetFiles(dir)); // no final file, no .part
        Assert.False(Assert.Single(await store.ListAsync()).Installed);
    }

    [Fact]
    public async Task A_size_mismatch_leaves_nothing_installed()
    {
        var data = Bytes(5000);
        WriteManifest(_paths, ManifestJson(FileUrl(Source(data)), data, size: 4999));
        using var store = Store();

        var ex = await Assert.ThrowsAsync<ModelStoreException>(() => store.InstallAsync("testmodel"));

        Assert.Contains("bytes", ex.Message);
        Assert.Empty(Directory.GetFiles(Path.Combine(_paths.ModelsRoot, "testmodel")));
    }

    [Fact]
    public async Task A_missing_source_is_a_readable_error_and_installs_nothing()
    {
        var data = Bytes(100);
        WriteManifest(_paths, ManifestJson(FileUrl(Path.Combine(_paths.Scratch, "nope.bin")), data));
        using var store = Store();
        var ex = await Assert.ThrowsAsync<ModelStoreException>(() => store.InstallAsync("testmodel"));
        Assert.Contains("nope.bin", ex.Message);
        Assert.False(Assert.Single(await store.ListAsync()).Installed);
    }

    [Fact]
    public async Task A_half_downloaded_part_file_resumes_from_where_it_stopped()
    {
        var data = Bytes(2_000_000);
        WriteManifest(_paths, ManifestJson(FileUrl(Source(data)), data));
        string dir = Path.Combine(_paths.ModelsRoot, "testmodel");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "weights.bin.part"), data[..777_777]);
        using var store = Store();
        Assert.Equal(777_777, Assert.Single(await store.ListAsync()).PartialBytes);

        await store.InstallAsync("testmodel");

        Assert.Equal(data, File.ReadAllBytes(Path.Combine(dir, "weights.bin")));
        Assert.False(File.Exists(Path.Combine(dir, "weights.bin.part")));
    }

    [Fact]
    public async Task A_corrupt_part_file_is_discarded_and_the_download_starts_over()
    {
        var data = Bytes(1_000_000);
        WriteManifest(_paths, ManifestJson(FileUrl(Source(data)), data));
        string dir = Path.Combine(_paths.ModelsRoot, "testmodel");
        Directory.CreateDirectory(dir);
        var junk = Bytes(400_000, seed: 3); // not a prefix of the real data
        File.WriteAllBytes(Path.Combine(dir, "weights.bin.part"), junk);
        using var store = Store();

        await store.InstallAsync("testmodel");

        Assert.Equal(data, File.ReadAllBytes(Path.Combine(dir, "weights.bin")));
        Assert.False(File.Exists(Path.Combine(dir, "weights.bin.part")));
    }

    [Fact]
    public async Task A_part_file_larger_than_the_manifest_size_is_discarded()
    {
        var data = Bytes(10_000);
        WriteManifest(_paths, ManifestJson(FileUrl(Source(data)), data));
        string dir = Path.Combine(_paths.ModelsRoot, "testmodel");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "weights.bin.part"), Bytes(50_000, seed: 4));
        using var store = Store();
        await store.InstallAsync("testmodel");
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(dir, "weights.bin")));
    }

    [Fact]
    public async Task Cancelling_keeps_the_part_file_so_the_install_can_continue()
    {
        var data = Bytes(20_000_000);
        WriteManifest(_paths, ManifestJson(FileUrl(Source(data)), data));
        using var store = Store();
        using var cts = new CancellationTokenSource();
        var progress = new CancelAfterFirstBytes(cts);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.InstallAsync("testmodel", progress, cts.Token));
        string part = Path.Combine(_paths.ModelsRoot, "testmodel", "weights.bin.part");
        Assert.True(File.Exists(part));
        Assert.False(Assert.Single(await store.ListAsync()).Installed);

        await store.InstallAsync("testmodel");
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(_paths.ModelsRoot, "testmodel", "weights.bin")));
    }

    private sealed class CancelAfterFirstBytes(CancellationTokenSource cts) : IProgress<ModelInstallProgress>
    {
        public void Report(ModelInstallProgress value) { if (value.FileBytes > 0) cts.Cancel(); }
    }

    [Fact]
    public async Task Installing_again_skips_files_that_are_already_in_place()
    {
        var data = Bytes(10_000);
        string source = Source(data);
        WriteManifest(_paths, ManifestJson(FileUrl(source), data));
        using var store = Store();
        await store.InstallAsync("testmodel");
        File.Delete(source); // a second install must not need the source

        await store.InstallAsync("testmodel");

        Assert.True(Assert.Single(await store.ListAsync()).Installed);
    }

    [Fact]
    public async Task Verify_finds_a_changed_file_and_a_missing_one_and_remove_clears_the_model()
    {
        var data = Bytes(10_000);
        WriteManifest(_paths, ManifestJson(FileUrl(Source(data)), data));
        using var store = Store();
        await store.InstallAsync("testmodel");
        string installed = Path.Combine(_paths.ModelsRoot, "testmodel", "weights.bin");

        var flipped = (byte[])data.Clone();
        flipped[5000] ^= 0xFF;
        File.WriteAllBytes(installed, flipped);
        var bad = await store.VerifyAsync("testmodel");
        Assert.False(bad.Ok);
        Assert.Contains("SHA-256", Assert.Single(bad.Problems));

        File.Delete(installed);
        Assert.Contains("missing", Assert.Single((await store.VerifyAsync("testmodel")).Problems));

        Assert.True(await store.RemoveAsync("testmodel"));
        Assert.False(Directory.Exists(Path.Combine(_paths.ModelsRoot, "testmodel")));
        Assert.False(await store.RemoveAsync("testmodel"));
        Assert.True(File.Exists(Path.Combine(_paths.ModelsRoot, "manifest.json")));
    }

    [Fact]
    public async Task Remove_and_install_refuse_ids_that_are_paths_or_unknown()
    {
        using var store = Store();
        await Assert.ThrowsAsync<ModelStoreException>(() => store.RemoveAsync("../data"));
        await Assert.ThrowsAsync<ModelStoreException>(() => store.InstallAsync("../data"));
        var ex = await Assert.ThrowsAsync<ModelStoreException>(() => store.InstallAsync("nope"));
        Assert.Contains("nope", ex.Message);
    }

    [Fact]
    public async Task A_broken_manifest_on_disk_is_a_readable_error_naming_the_file()
    {
        WriteManifest(_paths, "{\"format\":1,\"models\":[{\"id\":\"x\",\"engine\":\"onnx\",\"sources\":[\"a\"],\"samplerate\":44100,\"channels\":2,\"segment_samples\":1,\"files\":[{\"name\":\"../x\",\"url\":\"https://e.com/x\",\"sha256\":\"" + new string('a', 64) + "\"}]}]}");
        using var store = Store();
        var ex = await Assert.ThrowsAsync<ModelStoreException>(() => store.LoadManifestAsync());
        Assert.Contains("manifest.json", ex.Message);
    }

    [Fact]
    public async Task A_manifest_can_be_a_local_file_named_by_setting_or_environment()
    {
        var data = Bytes(100);
        string manifest = Path.Combine(_paths.Scratch, "elsewhere.json");
        File.WriteAllText(manifest, ManifestJson(FileUrl(Source(data)), data, id: "elsewhere"));

        using var byPath = Store(manifest);
        using var byUrl = Store(FileUrl(manifest));
        Assert.Equal("elsewhere", Assert.Single((await byPath.LoadManifestAsync()).Manifest.Models).Id);
        Assert.Equal("elsewhere", Assert.Single((await byUrl.LoadManifestAsync()).Manifest.Models).Id);
        Assert.False(File.Exists(Path.Combine(_paths.ModelsRoot, "manifest.json"))); // the default is not written over a named manifest
    }

    [Fact]
    public async Task A_relative_manifest_location_is_rejected()
    {
        using var store = Store("models/manifest.json");
        await Assert.ThrowsAsync<ModelStoreException>(() => store.LoadManifestAsync());
    }
}

/// <summary>The store against a loopback HTTP server. Opens sockets, so these share one collection.</summary>
[Collection("http-fixture")]
public class ModelStoreHttpTests : IDisposable
{
    private readonly ModelTestPaths _paths = new();

    public void Dispose() => _paths.Dispose();

    [Fact]
    public async Task Install_from_a_local_http_server_downloads_verifies_and_renames()
    {
        var data = Bytes(4_000_000);
        using var server = new HttpBlobServer(data);
        WriteManifest(_paths, ManifestJson(server.Url, data));
        using var store = new ModelStore(_paths);

        await store.InstallAsync("testmodel");

        string dir = Path.Combine(_paths.ModelsRoot, "testmodel");
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(dir, "weights.bin")));
        Assert.Empty(Directory.GetFiles(dir, "*.part"));
        Assert.Equal(new[] { "" }, server.RangesSeen); // one plain request
    }

    [Fact]
    public async Task A_hash_mismatch_over_http_leaves_nothing_installed()
    {
        var data = Bytes(50_000);
        using var server = new HttpBlobServer(data);
        WriteManifest(_paths, ManifestJson(server.Url, data, sha: Sha(Bytes(50_000, seed: 1))));
        using var store = new ModelStore(_paths);

        await Assert.ThrowsAsync<ModelStoreException>(() => store.InstallAsync("testmodel"));

        Assert.Empty(Directory.GetFiles(Path.Combine(_paths.ModelsRoot, "testmodel")));
        Assert.False(Assert.Single(await store.ListAsync()).Installed);
    }

    [Fact]
    public async Task A_dropped_connection_leaves_a_part_file_and_the_next_install_resumes_with_a_range_request()
    {
        var data = Bytes(3_000_000);
        using var server = new HttpBlobServer(data) { CutAfterBytes = 1_200_000 };
        WriteManifest(_paths, ManifestJson(server.Url, data));
        using var store = new ModelStore(_paths);

        var ex = await Assert.ThrowsAsync<ModelStoreException>(() => store.InstallAsync("testmodel"));
        Assert.Contains("again", ex.Message);

        string dir = Path.Combine(_paths.ModelsRoot, "testmodel");
        string part = Path.Combine(dir, "weights.bin.part");
        Assert.False(File.Exists(Path.Combine(dir, "weights.bin")));
        Assert.False(Assert.Single(await store.ListAsync()).Installed);
        long kept = File.Exists(part) ? new FileInfo(part).Length : 0;
        Assert.InRange(kept, 0, 1_200_000);

        await store.InstallAsync("testmodel");

        Assert.Equal(data, File.ReadAllBytes(Path.Combine(dir, "weights.bin")));
        Assert.False(File.Exists(part));
        Assert.Equal(kept > 0 ? $"bytes={kept}-" : "", server.RangesSeen[^1]);
    }

    [Fact]
    public async Task A_seeded_part_file_is_continued_with_a_range_request_and_only_the_rest_is_sent()
    {
        var data = Bytes(1_500_000);
        using var server = new HttpBlobServer(data);
        WriteManifest(_paths, ManifestJson(server.Url, data));
        string dir = Path.Combine(_paths.ModelsRoot, "testmodel");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "weights.bin.part"), data[..600_000]);
        using var store = new ModelStore(_paths);

        await store.InstallAsync("testmodel");

        Assert.Equal(data, File.ReadAllBytes(Path.Combine(dir, "weights.bin")));
        Assert.Equal(new[] { "bytes=600000-" }, server.RangesSeen);
    }

    [Fact]
    public async Task A_server_that_ignores_the_range_header_restarts_the_file_cleanly()
    {
        var data = Bytes(800_000);
        using var server = new HttpBlobServer(data) { IgnoreRange = true };
        WriteManifest(_paths, ManifestJson(server.Url, data));
        string dir = Path.Combine(_paths.ModelsRoot, "testmodel");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "weights.bin.part"), data[..300_000]);
        using var store = new ModelStore(_paths);

        await store.InstallAsync("testmodel");

        Assert.Equal(data, File.ReadAllBytes(Path.Combine(dir, "weights.bin")));
    }

    [Fact]
    public async Task A_corrupt_part_file_over_http_costs_one_extra_full_download_not_a_failure()
    {
        var data = Bytes(500_000);
        using var server = new HttpBlobServer(data);
        WriteManifest(_paths, ManifestJson(server.Url, data));
        string dir = Path.Combine(_paths.ModelsRoot, "testmodel");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "weights.bin.part"), Bytes(100_000, seed: 55));
        using var store = new ModelStore(_paths);

        await store.InstallAsync("testmodel");

        Assert.Equal(data, File.ReadAllBytes(Path.Combine(dir, "weights.bin")));
        Assert.Equal(new[] { "bytes=100000-", "" }, server.RangesSeen);
    }

    [Fact]
    public async Task A_manifest_url_is_fetched_cached_and_used_from_the_cache_when_the_server_is_gone()
    {
        var data = Bytes(1000);
        string json = ManifestJson("file:///nowhere/weights.bin", data, id: "remote-model");
        using var server = new HttpBlobServer(System.Text.Encoding.UTF8.GetBytes(json));
        using var store = new ModelStore(_paths, new ModelStoreOptions(server.Url));

        var fresh = await store.LoadManifestAsync();
        Assert.Equal("remote-model", Assert.Single(fresh.Manifest.Models).Id);
        Assert.Null(fresh.Warning);

        server.Dispose();
        var cached = await store.LoadManifestAsync();
        Assert.Equal("remote-model", Assert.Single(cached.Manifest.Models).Id);
        Assert.NotNull(cached.Warning);
        Assert.Contains("saved copy", cached.Warning);
    }

    [Fact]
    public async Task A_manifest_url_that_is_down_with_no_saved_copy_is_a_readable_error()
    {
        var server = new HttpBlobServer(Bytes(10));
        string url = server.Url;
        server.Dispose();
        using var store = new ModelStore(_paths, new ModelStoreOptions(url));
        var ex = await Assert.ThrowsAsync<ModelStoreException>(() => store.LoadManifestAsync());
        Assert.Contains("no saved copy", ex.Message);
    }

    [Fact]
    public async Task An_invalid_remote_manifest_is_not_cached_and_does_not_replace_a_good_copy()
    {
        var data = Bytes(10);
        string good = ManifestJson("file:///x", data, id: "good");
        using var server = new HttpBlobServer(System.Text.Encoding.UTF8.GetBytes(good));
        using var store = new ModelStore(_paths, new ModelStoreOptions(server.Url));
        await store.LoadManifestAsync();

        string cache = Path.Combine(_paths.ModelsRoot, "manifest.remote.json");
        string before = File.ReadAllText(cache);
        server.Dispose();
        using var bad = new HttpBlobServer(System.Text.Encoding.UTF8.GetBytes("{\"format\":1,\"models\":[{\"id\":\"x\"}]}"));
        using var store2 = new ModelStore(_paths, new ModelStoreOptions(bad.Url));
        var result = await store2.LoadManifestAsync();

        Assert.Equal("good", Assert.Single(result.Manifest.Models).Id);
        Assert.Contains("not valid", result.Warning);
        Assert.Equal(before, File.ReadAllText(cache));
    }
}
