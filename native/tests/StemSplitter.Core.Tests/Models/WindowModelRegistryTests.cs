#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Engine;
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;
using static StemSplitter.Core.Tests.Models.ModelTestData;

namespace StemSplitter.Core.Tests.Models;

public class WindowModelRegistryTests : IDisposable
{
    private readonly ModelTestPaths _paths = new();

    public void Dispose() => _paths.Dispose();

    private sealed class StubFactory(string kind, Capability? check = null) : IWindowModelFactory
    {
        public string Kind => kind;
        public int Created { get; private set; }
        public Task<Capability> CheckAsync(ModelEntry entry, string modelDirectory, CancellationToken ct) => Task.FromResult(check ?? Capability.Yes);
        public IWindowModel Create(ModelEntry entry, string modelDirectory)
        {
            Created++;
            return new FakeWindowModel(entry.Sources, entry.Id, entry.SegmentSamples);
        }
    }

    private WindowModelRegistry Registry(ModelStore store, params IWindowModelFactory[] factories) => new(store, factories);

    /// <summary>A python-only htdemucs manifest (the first-run default builds a coreml model since D7).</summary>
    private void WritePythonManifest() => WriteManifest(_paths, """
        {"format":1,"models":[{"id":"htdemucs","engine":"python","sources":["drums","bass","other","vocals"],"samplerate":44100,"channels":2,"segment_samples":343980,"license_note":"test"}]}
        """);

    [Fact]
    public async Task The_python_entry_needs_no_files_and_builds_through_its_factory()
    {
        WritePythonManifest();
        using var store = new ModelStore(_paths);
        var factory = new StubFactory("python");
        var registry = Registry(store, factory);

        Assert.True((await registry.CheckAsync("htdemucs")).Supported);
        using var model = await registry.CreateAsync("htdemucs");

        Assert.Equal("htdemucs", model.Descriptor.Id);
        Assert.Equal(1, factory.Created);
    }

    [Fact]
    public async Task A_kind_nobody_registered_is_a_readable_reason_and_an_engine_exception()
    {
        var data = Bytes(10);
        WriteManifest(_paths, ManifestJson("file:///x", data));
        using var store = new ModelStore(_paths);
        var registry = Registry(store, new StubFactory("python"));

        var check = await registry.CheckAsync("testmodel");
        Assert.False(check.Supported);
        Assert.Contains("fake-native", check.Reason);
        Assert.Contains("testmodel", check.Reason);

        var ex = await Assert.ThrowsAsync<EngineException>(() => registry.CreateAsync("testmodel"));
        Assert.Equal(check.Reason, ex.Message);
    }

    [Fact]
    public async Task A_model_that_is_not_installed_says_so_and_works_once_installed()
    {
        var data = Bytes(2000);
        string src = Path.Combine(_paths.Scratch, "w.bin");
        File.WriteAllBytes(src, data);
        WriteManifest(_paths, ManifestJson(FileUrl(src), data));
        using var store = new ModelStore(_paths);
        var factory = new StubFactory("fake-native");
        var registry = Registry(store, factory);

        var before = await registry.CheckAsync("testmodel");
        Assert.False(before.Supported);
        Assert.Contains("not downloaded", before.Reason);
        await Assert.ThrowsAsync<EngineException>(() => registry.CreateAsync("testmodel"));
        Assert.Equal(0, factory.Created);

        await store.InstallAsync("testmodel");
        Assert.True((await registry.CheckAsync("testmodel")).Supported);
        using var model = await registry.CreateAsync("testmodel");
        Assert.Equal(1, factory.Created);
    }

    [Fact]
    public async Task An_unknown_model_and_a_factory_that_says_no_are_both_readable()
    {
        WritePythonManifest();
        using var store = new ModelStore(_paths);
        var registry = Registry(store, new StubFactory("python", Capability.No("Python is not set up.")));

        var unknown = await registry.CheckAsync("nope");
        Assert.False(unknown.Supported);
        Assert.Contains("nope", unknown.Reason);

        var refused = await registry.CheckAsync("htdemucs");
        Assert.False(refused.Supported);
        Assert.Equal("Python is not set up.", refused.Reason);
        var ex = await Assert.ThrowsAsync<EngineException>(() => registry.CreateAsync("htdemucs"));
        Assert.Equal("Python is not set up.", ex.Message);
    }

    [Fact]
    public async Task A_broken_manifest_is_a_reason_not_a_crash()
    {
        WriteManifest(_paths, "not json");
        using var store = new ModelStore(_paths);
        var registry = Registry(store, new StubFactory("python"));
        var check = await registry.CheckAsync("htdemucs");
        Assert.False(check.Supported);
        Assert.Contains("JSON", check.Reason);
    }

    [Fact]
    public void Kinds_lists_what_was_registered_and_a_later_registration_wins()
    {
        using var store = new ModelStore(_paths);
        var first = new StubFactory("python");
        var second = new StubFactory("python");
        var registry = Registry(store, first, second, new StubFactory("fake-native"));
        Assert.Equal(new[] { "fake-native", "python" }, registry.Kinds.OrderBy(k => k));
    }
}
