using Microsoft.Extensions.Logging;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;
using StemSplitter.Engine.Python;
using StemSplitter.Core.Localization;

namespace StemSplitter.Hosting;

/// <summary>
/// Builds the <c>python</c> engine kind. It needs no model files: the entry is satisfied when the interpreter runs and
/// <c>stem_splitter</c>, <c>demucs</c> and <c>torch</c> can be found by it (checked with <c>importlib</c>, without
/// importing torch, so the check takes a fraction of a second).
/// </summary>
public sealed class PythonWindowModelFactory : IWindowModelFactory
{
    private readonly IProcessRunner _runner;
    private readonly PythonInterpreterLocator _locator;
    private readonly PythonWindowModelOptions _options;
    private readonly ILoggerFactory _loggers;
    private bool _verified;

    private const string Probe =
        "import importlib.util as u, sys\n"
        + "missing = [m for m in ('stem_splitter', 'demucs', 'torch') if u.find_spec(m) is None]\n"
        + "print(','.join(missing))\n"
        + "sys.exit(3 if missing else 0)\n";

    public PythonWindowModelFactory(IProcessRunner runner, PythonInterpreterLocator locator, PythonWindowModelOptions options, ILoggerFactory loggers)
    {
        _runner = runner;
        _locator = locator;
        _options = options;
        _loggers = loggers;
    }

    public string Kind => ModelManifest.PythonEngine;

    public async Task<Capability> CheckAsync(ModelEntry entry, string modelDirectory, CancellationToken ct)
    {
        if (_verified) return Capability.Yes;
        PythonLocation location;
        try { location = _locator.Locate(_options.PythonPath); }
        catch (EngineException ex) { return Capability.No(ex.Message); }

        ProcessResult result;
        try
        {
            result = await _runner.RunAsync(new ProcessSpec(location.Python, new[] { "-c", Probe }, location.ProjectRoot), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            return Capability.No($"The Python interpreter could not be run ({location.Python}): {ex.Message}");
        }

        if (result.ExitCode == 0) { _verified = true; return Capability.Yes; }
        string missing = result.StandardOutput.Trim();
        return Capability.No(result.ExitCode == 3 && missing.Length > 0
            ? $"The Python engine at {location.Python} is missing: {missing.Replace(",", ", ")}. Install the project into that environment."
            : $"The Python interpreter at {location.Python} did not run the engine check (exit code {result.ExitCode}).");
    }

    public IWindowModel Create(ModelEntry entry, string modelDirectory) =>
        new PythonWindowModel(_runner, _options with { Model = entry.Id }, _locator, _loggers.CreateLogger<PythonWindowModel>());
}

/// <summary>Builds <c>python</c> models as <see cref="FakeWindowModel"/> in tests: no process, no files, always available.</summary>
internal sealed class FakeWindowModelFactory : IWindowModelFactory
{
    public string Kind => ModelManifest.PythonEngine;

    public Task<Capability> CheckAsync(ModelEntry entry, string modelDirectory, CancellationToken ct) => Task.FromResult(Capability.Yes);

    public IWindowModel Create(ModelEntry entry, string modelDirectory) =>
        new FakeWindowModel(entry.Sources, entry.Id, entry.SegmentSamples);
}
