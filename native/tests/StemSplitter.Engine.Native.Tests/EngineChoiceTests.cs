#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Engine;
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;
using StemSplitter.Hosting;

namespace StemSplitter.Engine.Native.Tests;

/// <summary>
/// Which engine runs a model: the native kind when its model is installed and it can run, the Python fallback
/// otherwise, and <c>STEM_ENGINE</c> (passed in as <see cref="WindowModelRegistryOptions.ForcedEngine"/>) overriding both.
/// </summary>
public class EngineChoiceTests : IDisposable
{
    private readonly TempPaths _paths = new();

    public void Dispose() => _paths.Dispose();

    private (WindowModelRegistry Registry, StubFactory Native, StubFactory Python, ModelStore Store) Build(
        string? forced = null, string? fallback = "python", Capability? nativeCheck = null, Capability? pythonCheck = null)
    {
        var store = new ModelStore(_paths);
        var native = new StubFactory(NativeWindowModel.EngineKind, nativeCheck);
        var python = new StubFactory("python", pythonCheck);
        var registry = new WindowModelRegistry(store, new IWindowModelFactory[] { python, native }, new WindowModelRegistryOptions(forced, fallback));
        return (registry, native, python, store);
    }

    [Fact]
    public async Task The_native_engine_runs_when_its_model_is_installed()
    {
        Manifests.Write(_paths, Manifests.CoreMLJson());
        Manifests.FakeInstall(_paths);
        var (registry, native, python, store) = Build();
        using var _ = store;

        var choice = await registry.ChooseAsync("htdemucs");
        using var model = await registry.CreateAsync("htdemucs");

        Assert.True(choice.Capability.Supported);
        Assert.Equal("coreml", choice.Entry!.Engine);
        Assert.Null(choice.FallbackReason);
        Assert.Equal(1, native.Created);
        Assert.Equal(0, python.Created);
    }

    [Fact]
    public async Task Without_the_native_model_installed_the_python_engine_runs_and_says_why()
    {
        Manifests.Write(_paths, Manifests.CoreMLJson());
        var (registry, native, python, store) = Build();
        using var _ = store;

        var choice = await registry.ChooseAsync("htdemucs");
        using var model = await registry.CreateAsync("htdemucs");

        Assert.True(choice.Capability.Supported);
        Assert.Equal("python", choice.Entry!.Engine);
        Assert.Empty(choice.Entry.Files);
        Assert.Contains("not downloaded", choice.FallbackReason);
        Assert.Equal(0, native.Created);
        Assert.Equal(1, python.Created);
        Assert.Equal("htdemucs", model.Descriptor.Id);
    }

    [Fact]
    public async Task A_native_engine_that_cannot_run_here_falls_back_to_python()
    {
        Manifests.Write(_paths, Manifests.CoreMLJson());
        Manifests.FakeInstall(_paths);
        var (registry, _, python, store) = Build(nativeCheck: Capability.No("The Core ML engine runs only on macOS."));
        using var __ = store;

        var choice = await registry.ChooseAsync("htdemucs");

        Assert.Equal("python", choice.Entry!.Engine);
        Assert.Equal("The Core ML engine runs only on macOS.", choice.FallbackReason);
    }

    [Fact]
    public async Task Forcing_python_runs_the_sidecar_even_with_the_native_model_installed()
    {
        Manifests.Write(_paths, Manifests.CoreMLJson());
        Manifests.FakeInstall(_paths);
        var (registry, native, python, store) = Build(forced: "python");
        using var _ = store;

        using var model = await registry.CreateAsync("htdemucs");

        Assert.Equal(0, native.Created);
        Assert.Equal(1, python.Created);
        Assert.Contains("STEM_ENGINE=python", (await registry.ChooseAsync("htdemucs")).FallbackReason);
    }

    [Fact]
    public async Task Forcing_the_native_engine_never_falls_back()
    {
        Manifests.Write(_paths, Manifests.CoreMLJson());
        var (registry, _, python, store) = Build(forced: "coreml");
        using var __ = store;

        var check = await registry.CheckAsync("htdemucs");
        Assert.False(check.Supported);
        Assert.Contains("not downloaded", check.Reason);
        await Assert.ThrowsAsync<EngineException>(() => registry.CreateAsync("htdemucs"));
        Assert.Equal(0, python.Created);
    }

    [Fact]
    public async Task Forcing_a_kind_the_manifest_does_not_name_is_a_readable_reason()
    {
        Manifests.Write(_paths, Manifests.PythonJson);
        var (registry, _, _, store) = Build(forced: "coreml"); // this manifest runs htdemucs on python
        using var __ = store;

        var check = await registry.CheckAsync("htdemucs");

        Assert.False(check.Supported);
        Assert.Contains("STEM_ENGINE", check.Reason);
        Assert.Contains("\"python\"", check.Reason);
    }

    [Fact]
    public async Task A_model_that_is_not_set_up_is_said_plainly_and_the_python_reason_is_only_in_the_detail()
    {
        Manifests.Write(_paths, Manifests.CoreMLJson());
        var (registry, _, python, store) = Build(pythonCheck: Capability.No("No Python engine was found."));
        using var _ = store;

        var ex = await Assert.ThrowsAsync<EngineException>(() => registry.CreateAsync("htdemucs"));

        Assert.True(ex.IsModelNotSetUp);
        Assert.Equal(EngineException.ModelNotSetUpSentence, ex.Message);
        Assert.DoesNotContain("ython", ex.Message);
        Assert.Contains("not downloaded", ex.Detail);
        Assert.Contains("No Python engine was found.", ex.Detail);
        Assert.DoesNotContain("ython", (await registry.CheckAsync("htdemucs")).Reason); // what doctor and the benchmark show
        Assert.Equal(0, python.Created);
    }

    [Fact]
    public async Task When_the_model_is_installed_and_neither_engine_can_run_both_reasons_are_given()
    {
        Manifests.Write(_paths, Manifests.CoreMLJson());
        Manifests.FakeInstall(_paths);
        var (registry, _, _, store) = Build(nativeCheck: Capability.No("The Core ML engine runs only on macOS."), pythonCheck: Capability.No("Python is not set up."));
        using var __ = store;

        var check = await registry.CheckAsync("htdemucs");
        var ex = await Assert.ThrowsAsync<EngineException>(() => registry.CreateAsync("htdemucs"));

        Assert.False(ex.IsModelNotSetUp); // setting it up again would not help
        Assert.False(check.Supported);
        Assert.Contains("only on macOS", check.Reason);
        Assert.Contains("Python is not set up.", check.Reason);
    }

    [Fact]
    public async Task Without_a_fallback_the_reason_is_returned_as_before()
    {
        Manifests.Write(_paths, Manifests.CoreMLJson());
        var (registry, _, python, store) = Build(fallback: null);
        using var _ = store;

        var check = await registry.CheckAsync("htdemucs");

        Assert.False(check.Supported);
        Assert.Contains("not downloaded", check.Reason);
        Assert.Equal(0, python.Created);
    }

    [Fact]
    public async Task Load_progress_reaches_the_factory()
    {
        Manifests.Write(_paths, Manifests.CoreMLJson());
        Manifests.FakeInstall(_paths);
        var (registry, native, _, store) = Build();
        using var _ = store;
        var progress = new ProgressLog();

        using var model = await registry.CreateAsync("htdemucs", progress);

        Assert.Same(progress, native.LastProgress);
        Assert.Equal(new[] { EngineLoadStage.Ready }, progress.Stages);
    }

    [Fact]
    public async Task The_production_host_registers_both_engines_and_builds_nothing_until_asked()
    {
        var options = HostOptions.ForTests(_paths.Root) with { UseFakes = false };
        await using var host = StemSplitterHost.Create(options);

        var registry = host.Get<WindowModelRegistry>();

        Assert.Equal(new[] { "coreml", "python" }, registry.Kinds.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal("python", registry.Options.FallbackEngine);
        Assert.NotNull(host.Get<EngineLoadMonitor>());
    }

    [Fact]
    public async Task The_test_host_stays_on_the_fake_python_engine()
    {
        await using var host = StemSplitterHost.Create(HostOptions.ForTests(_paths.Root));
        var registry = host.Get<WindowModelRegistry>();

        Assert.Equal(new[] { "python" }, registry.Kinds);
        Assert.Null(registry.Options.ForcedEngine);
    }
}
