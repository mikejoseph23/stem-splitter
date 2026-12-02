using System.Diagnostics;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Models;
using StemSplitter.Core.Tests;
using StemSplitter.Hosting;

namespace StemSplitter.Engine.Native.Tests;

/// <summary>
/// The real native model for the slow lane. The export runs once per machine into
/// <c>native/artifacts/test-data/</c> (gitignored; <c>scripts/export_native_model.py</c> in the export venv, about
/// 20 s), and every fixture installs it into its own temp data root through the model store, from the zip the
/// manifest names, exactly as a user's install does. The real data root is never touched.
/// </summary>
internal static class NativeTestModel
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static string NativeDir { get; } = Path.GetDirectoryName(GoldenFiles.Root)!;
    public static string RepoDir { get; } = Path.GetDirectoryName(NativeDir)!;
    public static string ExportDataRoot { get; } = Path.Combine(NativeDir, "artifacts", "test-data");
    public static string ExportVenvPython { get; } = Path.Combine(NativeDir, "spikes", "engine", ".venv-export", "bin", "python");
    private static string ExportedHashFile(int macOS) => Path.Combine(ExportDataRoot, "models", "htdemucs",
        macOS == 15 ? "htdemucs.net.mlpackage.tree.sha256" : $"htdemucs.macos{macOS}.net.mlpackage.tree.sha256");

    /// <summary>
    /// Exports the model once per machine: the macOS 15 package by default, or the macOS 14 (Sonoma) one beside it
    /// (M23; the manifest then holds an entry per macOS range). Fails the test with the command to run if the export
    /// venv is missing.
    /// </summary>
    public static async Task EnsureExportedAsync(int macOS = 15)
    {
        await Gate.WaitAsync();
        try
        {
            if (File.Exists(ExportedHashFile(macOS)) && File.Exists(Path.Combine(ExportDataRoot, "models", "manifest.json"))) return;
            if (!File.Exists(ExportVenvPython))
                Assert.Fail($"The native model is not exported and the export venv is missing. Create it and export once:\n" +
                            "  uv venv --python 3.12 native/spikes/engine/.venv-export\n" +
                            "  uv pip install --python native/spikes/engine/.venv-export/bin/python -e \".[export]\"\n" +
                            $"  native/spikes/engine/.venv-export/bin/python scripts/export_native_model.py --data-dir {ExportDataRoot}");

            var psi = new ProcessStartInfo(ExportVenvPython)
            {
                WorkingDirectory = RepoDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (string arg in new[] { "scripts/export_native_model.py", "--data-dir", ExportDataRoot, "--macos", macOS.ToString(System.Globalization.CultureInfo.InvariantCulture) })
                psi.ArgumentList.Add(arg);
            using var process = Process.Start(psi)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            if (process.ExitCode != 0)
                Assert.Fail($"The native model export failed (exit {process.ExitCode}):\n{await stdout}\n{await stderr}");
        }
        finally { Gate.Release(); }
    }
}

/// <summary>
/// One temp data root with the native model installed from the export's zip, a production host over it, and the
/// model loaded once through the registry (a first-ever compile into the temp root's cache).
/// </summary>
public sealed class NativeModelFixture : IAsyncLifetime
{
    private readonly string _temp = Directory.CreateTempSubdirectory("stem-native-slow").FullName;

    internal ProgressLog FirstLoadProgress { get; } = new();

    public string DataRoot => Path.Combine(_temp, "data");

    public StemSplitterHost Host { get; private set; } = null!;

    public NativeWindowModel Model { get; private set; } = null!;

    public double InstallSeconds { get; private set; }

    public double FirstLoadSeconds { get; private set; }

    public async ValueTask InitializeAsync()
    {
        await NativeTestModel.EnsureExportedAsync();

        // The export's manifest names its zip by an absolute file URL; the store downloads, verifies and unpacks it.
        Directory.CreateDirectory(Path.Combine(DataRoot, "models"));
        File.Copy(Path.Combine(NativeTestModel.ExportDataRoot, "models", "manifest.json"), Path.Combine(DataRoot, "models", "manifest.json"));

        Host = StemSplitterHost.Create(HostOptions.ForTests(_temp) with { UseFakes = false });
        var watch = Stopwatch.StartNew();
        await Host.Get<ModelStore>().InstallAsync(DefaultManifest.DefaultModelId);
        InstallSeconds = watch.Elapsed.TotalSeconds;

        watch.Restart();
        var model = await Host.Get<WindowModelRegistry>().CreateAsync(DefaultManifest.DefaultModelId, FirstLoadProgress);
        FirstLoadSeconds = watch.Elapsed.TotalSeconds;
        Model = Assert.IsType<NativeWindowModel>(model);
    }

    /// <summary>Loads another instance from the same (now compiled) data root.</summary>
    public async Task<NativeWindowModel> LoadAgainAsync(IProgress<EngineLoadProgress>? progress = null) =>
        Assert.IsType<NativeWindowModel>(await Host.Get<WindowModelRegistry>().CreateAsync(DefaultManifest.DefaultModelId, progress));

    public async ValueTask DisposeAsync()
    {
        Model?.Dispose();
        if (Host is not null) await Host.DisposeAsync();
        try { Directory.Delete(_temp, recursive: true); }
        catch (IOException) { }
    }
}
