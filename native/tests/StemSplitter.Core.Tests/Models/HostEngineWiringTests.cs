#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;
using StemSplitter.Engine.Python;
using StemSplitter.Hosting;

namespace StemSplitter.Core.Tests.Models;

/// <summary>The composition root wires the store, registry, calibrator and benchmark; tests use the fakes.</summary>
public class HostEngineWiringTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("stem-host-engines").FullName;

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    [Fact]
    public async Task A_test_host_resolves_everything_and_builds_the_default_model_without_a_process()
    {
        await using var host = StemSplitterHost.Create(HostOptions.ForTests(_temp));

        var store = host.Get<ModelStore>();
        Assert.StartsWith(_temp, store.ModelsRoot);
        Assert.Same(store, host.Get<ModelStore>());
        Assert.Equal(new[] { "python" }, host.Get<WindowModelRegistry>().Kinds);
        Assert.NotNull(host.Get<TierCalibrator>());
        Assert.NotNull(host.Get<BenchmarkRunner>());

        using var model = await host.Get<WindowModelRegistry>().CreateAsync(DefaultManifest.DefaultModelId);
        Assert.Equal("htdemucs", model.Descriptor.Id);
        Assert.Equal(4, model.Descriptor.Sources.Count);
    }

    [Fact]
    public async Task The_test_host_calibrates_with_the_fake_model_and_saves_under_the_temp_data_root()
    {
        await using var host = StemSplitterHost.Create(HostOptions.ForTests(_temp));
        using var model = new FakeWindowModel();

        var cal = await host.Get<TierCalibrator>().EnsureAsync(model);

        // The fake model takes no time on the manual clock: a zero-length chunk never earns the fast tier.
        Assert.Equal(HardwareTier.Cpu, cal.Tier);
        Assert.True(File.Exists(Path.Combine(_temp, "data", "settings.json")));
    }

    private sealed class StubRunner(int exitCode, string output) : IProcessRunner
    {
        public int Runs { get; private set; }
        public Task<ProcessResult> RunAsync(ProcessSpec spec, CancellationToken ct = default)
        {
            Runs++;
            return Task.FromResult(new ProcessResult(exitCode, output, ""));
        }
        public IRunningProcess Start(ProcessSpec spec) => throw new NotSupportedException();
    }

    private (PythonWindowModelFactory Factory, StubRunner Runner) PythonFactory(int exitCode, string output, bool interpreterExists = true, string? configured = null)
    {
        string root = Path.Combine(_temp, "repo");
        Directory.CreateDirectory(Path.Combine(root, ".venv", "bin"));
        File.WriteAllText(Path.Combine(root, "pyproject.toml"), "");
        if (interpreterExists) File.WriteAllText(Path.Combine(root, ".venv", "bin", "python"), "");
        var runner = new StubRunner(exitCode, output);
        var locator = new PythonInterpreterLocator(_ => null, root, PlatformKind.MacOS);
        var factory = new PythonWindowModelFactory(runner, locator, new PythonWindowModelOptions { PythonPath = configured }, NullLoggerFactory.Instance);
        return (factory, runner);
    }

    private static ModelEntry Entry => DefaultManifest.Create(PlatformKind.MacOS).Models[0];

    [Fact]
    public async Task The_python_kind_is_satisfied_when_the_interpreter_and_packages_are_found_and_the_check_runs_once()
    {
        var (factory, runner) = PythonFactory(0, "");
        Assert.True((await factory.CheckAsync(Entry, _temp, default)).Supported);
        Assert.True((await factory.CheckAsync(Entry, _temp, default)).Supported);
        Assert.Equal(1, runner.Runs);
    }

    [Fact]
    public async Task A_missing_package_is_named_in_the_reason()
    {
        var (factory, _) = PythonFactory(3, "demucs,torch\n");
        var check = await factory.CheckAsync(Entry, _temp, default);
        Assert.False(check.Supported);
        Assert.Contains("demucs, torch", check.Reason);
    }

    [Fact]
    public async Task A_missing_interpreter_is_a_readable_reason_and_runs_nothing()
    {
        var (factory, runner) = PythonFactory(0, "", interpreterExists: false);
        var check = await factory.CheckAsync(Entry, _temp, default);
        Assert.False(check.Supported);
        Assert.Contains(".venv", check.Reason);
        Assert.Equal(0, runner.Runs);
    }

    [Fact]
    public async Task A_failed_check_is_retried_next_time_so_fixing_the_install_takes_effect()
    {
        var (factory, runner) = PythonFactory(3, "torch");
        await factory.CheckAsync(Entry, _temp, default);
        await factory.CheckAsync(Entry, _temp, default);
        Assert.Equal(2, runner.Runs);
    }
}
