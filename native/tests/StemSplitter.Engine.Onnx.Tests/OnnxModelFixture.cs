using System.Diagnostics;
using System.Security.Cryptography;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Models;
using StemSplitter.Core.Tests;
using StemSplitter.Hosting;

namespace StemSplitter.Engine.Onnx.Tests;

/// <summary>
/// The real network-only model for the slow lane, <c>htdemucs.net.onnx</c> (the M1 export; weights inside, or beside
/// it as one external weights file). Found at <c>STEM_ONNX_TEST_MODEL</c> (a graph file, or a folder holding one; the
/// Windows lane sets it), else <c>native/artifacts/test-data/onnx/</c>, else the engine spike's
/// <c>native/spikes/engine/models/</c>; exported into the first of those with the export venv when none exists.
/// </summary>
internal static class OnnxTestModel
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public const string ModelVariable = "STEM_ONNX_TEST_MODEL";

    /// <summary>What the Windows lane expects this machine to run on: <c>directml</c> or <c>cpu</c>; unset means either.</summary>
    public const string ExpectVariable = "STEM_ONNX_TEST_EXPECT";

    public static string NativeDir { get; } = Path.GetDirectoryName(GoldenFiles.Root)!;
    public static string RepoDir { get; } = Path.GetDirectoryName(NativeDir)!;
    public static string ExportDir { get; } = Path.Combine(NativeDir, "artifacts", "test-data", "onnx");
    private static string SpikeModel { get; } = Path.Combine(NativeDir, "spikes", "engine", "models", "htdemucs.net.onnx");
    private static string ExportVenvPython { get; } = Path.Combine(NativeDir, "spikes", "engine", ".venv-export", "bin", "python");

    public static string? Expect => Environment.GetEnvironmentVariable(ExpectVariable) is { Length: > 0 } e ? e.Trim().ToLowerInvariant() : null;

    /// <summary>The graph file, exporting it once if there is none.</summary>
    public static async Task<string> FindAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (Environment.GetEnvironmentVariable(ModelVariable) is { Length: > 0 } given)
            {
                string graph = Directory.Exists(given) ? Directory.GetFiles(given, "*.onnx").Single() : given;
                if (!File.Exists(graph)) Assert.Fail($"{ModelVariable}={given} has no .onnx graph.");
                return graph;
            }
            foreach (string candidate in new[] { Path.Combine(ExportDir, "htdemucs.net.onnx"), SpikeModel })
                if (File.Exists(candidate)) return candidate;
            if (!File.Exists(ExportVenvPython))
                Assert.Fail("The ONNX model is not exported and the export venv is missing. Create it and export once:\n" +
                            "  uv venv --python 3.12 native/spikes/engine/.venv-export\n" +
                            "  uv pip install --python native/spikes/engine/.venv-export/bin/python -e \".[export]\"\n" +
                            $"  native/spikes/engine/.venv-export/bin/python scripts/export_native_model.py --target onnx-net --out {ExportDir}");

            var psi = new ProcessStartInfo(ExportVenvPython) { WorkingDirectory = RepoDir, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string arg in new[] { "scripts/export_native_model.py", "--target", "onnx-net", "--out", ExportDir }) psi.ArgumentList.Add(arg);
            using var process = Process.Start(psi)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            string exported = Path.Combine(ExportDir, "htdemucs.net.onnx");
            if (process.ExitCode != 0 || !File.Exists(exported))
                Assert.Fail($"The ONNX export failed (exit {process.ExitCode}):\n{await stdout}\n{await stderr}");
            return exported;
        }
        finally { Gate.Release(); }
    }
}

/// <summary>
/// One temp data root with the ONNX model installed through the model store from a local manifest (as a user's install
/// is, minus the template build W2 adds), a production host over it, and the model loaded twice through the registry: a
/// first load (which computes the self-check's CPU reference when the graphics card is tried) and the load every later
/// start makes. The second stays loaded for the tests.
/// </summary>
public sealed class OnnxModelFixture : IAsyncLifetime
{
    private readonly string _temp = Directory.CreateTempSubdirectory("stem-onnx-slow").FullName;

    internal ProgressLog FirstLoadProgress { get; } = new();
    internal ProgressLog CachedLoadProgress { get; } = new();

    public string DataRoot => Path.Combine(_temp, "data");
    public string GraphPath { get; private set; } = "";
    public StemSplitterHost Host { get; private set; } = null!;
    public OnnxWindowModel Model { get; private set; } = null!;
    public double InstallSeconds { get; private set; }
    public double FirstLoadSeconds { get; private set; }
    public double FirstReferenceSeconds { get; private set; }
    public double CachedLoadSeconds { get; private set; }

    public async ValueTask InitializeAsync()
    {
        GraphPath = await OnnxTestModel.FindAsync();
        var watch = Stopwatch.StartNew();
        await InstallAsync(GraphPath);
        InstallSeconds = watch.Elapsed.TotalSeconds;

        var registry = Host.Get<WindowModelRegistry>();
        watch.Restart();
        using (var first = Assert.IsType<OnnxWindowModel>(await registry.CreateAsync(DefaultManifest.DefaultModelId, FirstLoadProgress)))
        {
            FirstLoadSeconds = watch.Elapsed.TotalSeconds;
            FirstReferenceSeconds = first.ReferenceSeconds;
        }
        watch.Restart();
        Model = Assert.IsType<OnnxWindowModel>(await registry.CreateAsync(DefaultManifest.DefaultModelId, CachedLoadProgress));
        CachedLoadSeconds = watch.Elapsed.TotalSeconds;
    }

    /// <summary>A manifest whose htdemucs entry is this graph on the onnx engine, then the store's install (copy and verify).</summary>
    private async Task InstallAsync(string graph)
    {
        string sha;
        await using (var stream = File.OpenRead(graph)) sha = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream));
        long size = new FileInfo(graph).Length;
        string models = Path.Combine(DataRoot, "models");
        Directory.CreateDirectory(models);
        await File.WriteAllTextAsync(Path.Combine(models, "manifest.json"), $$"""
            {"format":1,"models":[{"id":"htdemucs","engine":"onnx","sources":["drums","bass","other","vocals"],
              "samplerate":44100,"channels":2,"segment_samples":343980,
              "files":[{"name":"htdemucs.net.onnx","url":"{{new Uri(graph).AbsoluteUri}}","sha256":"{{sha}}","size":{{size}}}],
              "license_note":"test"}]}
            """);
        // A graph with external weights brings its weights file along (the store installs the graph only).
        foreach (string weights in Directory.GetFiles(Path.GetDirectoryName(graph)!, "*.weights"))
        {
            Directory.CreateDirectory(Path.Combine(models, "htdemucs"));
            File.Copy(weights, Path.Combine(models, "htdemucs", Path.GetFileName(weights)), overwrite: true);
        }

        Host = StemSplitterHost.Create(HostOptions.ForTests(_temp) with { UseFakes = false, FakeAudioDevice = true, OnnxEngineOnEveryOS = true });
        await Host.Get<ModelStore>().InstallAsync(DefaultManifest.DefaultModelId);
    }

    /// <summary>Another instance from the same data root (the reference is cached by now).</summary>
    public async Task<OnnxWindowModel> LoadAgainAsync(IProgress<EngineLoadProgress>? progress = null) =>
        Assert.IsType<OnnxWindowModel>(await Host.Get<WindowModelRegistry>().CreateAsync(DefaultManifest.DefaultModelId, progress));

    public async ValueTask DisposeAsync()
    {
        Model?.Dispose();
        if (Host is not null) await Host.DisposeAsync();
        try { Directory.Delete(_temp, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
