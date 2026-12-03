using StemSplitter.Core.Engine;
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;

namespace StemSplitter.Engine.Native.Tests;

/// <summary>An <see cref="IAppPaths"/> rooted in a temp folder, deleted on dispose.</summary>
internal sealed class TempPaths : IAppPaths, IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("stem-native").FullName;

    public string LibraryRoot => Path.Combine(Root, "library");
    public string DataRoot => Path.Combine(Root, "data");
    public string ModelsRoot => Path.Combine(DataRoot, "models");
    public string LogsRoot => Path.Combine(DataRoot, "logs");
    public string SettingsFile => Path.Combine(DataRoot, "settings.json");
    public string ControlEndpoint => Path.Combine(DataRoot, "ctl.sock");
    public string RecordingsRoot => Path.Combine(Root, "recordings");

    public void Dispose()
    {
        try { Directory.Delete(Root, recursive: true); }
        catch (DirectoryNotFoundException) { }
    }
}

/// <summary>A factory that answers what it is told and builds fakes, counting what it was asked.</summary>
internal sealed class StubFactory(string kind, Capability? check = null) : IWindowModelFactory
{
    public string Kind => kind;
    public int Created { get; private set; }
    public IProgress<EngineLoadProgress>? LastProgress { get; private set; }

    public Task<Capability> CheckAsync(ModelEntry entry, string modelDirectory, CancellationToken ct) => Task.FromResult(check ?? Capability.Yes);

    public IWindowModel Create(ModelEntry entry, string modelDirectory) => Create(entry, modelDirectory, null);

    public IWindowModel Create(ModelEntry entry, string modelDirectory, IProgress<EngineLoadProgress>? progress)
    {
        Created++;
        LastProgress = progress;
        progress?.Report(new EngineLoadProgress(entry.Id, kind, EngineLoadStage.Ready, "ready"));
        return new FakeWindowModel(entry.Sources, entry.Id, entry.SegmentSamples);
    }
}

/// <summary>Collects progress synchronously (System.Progress posts to the thread pool, so its order is not guaranteed).</summary>
internal sealed class ProgressLog : IProgress<EngineLoadProgress>
{
    private readonly List<EngineLoadProgress> _items = new();

    public IReadOnlyList<EngineLoadProgress> Items { get { lock (_items) return _items.ToList(); } }

    public IReadOnlyList<EngineLoadStage> Stages => Items.Select(p => p.Stage).ToList();

    public void Report(EngineLoadProgress value) { lock (_items) _items.Add(value); }
}

internal static class Manifests
{
    public const string DummySha = "0000000000000000000000000000000000000000000000000000000000000000";

    /// <summary>A manifest whose htdemucs entry runs on <paramref name="engine"/> with one directory model file.</summary>
    public static string CoreMLJson(string engine = NativeWindowModel.EngineKind, string package = "htdemucs.net.mlpackage") =>
        $$"""
        {"format":1,"models":[{"id":"htdemucs","engine":"{{engine}}","sources":["drums","bass","other","vocals"],
          "samplerate":44100,"channels":2,"segment_samples":343980,
          "files":[{"name":"{{package}}","url":"file:///nowhere/{{package}}.zip","sha256":"{{DummySha}}","size":1,"unpack":"zip"}],
          "license_note":"test"}]}
        """;

    /// <summary>A python-only htdemucs manifest (the first-run default builds a coreml model since D7).</summary>
    public const string PythonJson = """
        {"format":1,"models":[{"id":"htdemucs","engine":"python","sources":["drums","bass","other","vocals"],
          "samplerate":44100,"channels":2,"segment_samples":343980,"license_note":"test"}]}
        """;

    public static void Write(IAppPaths paths, string json)
    {
        Directory.CreateDirectory(paths.ModelsRoot);
        File.WriteAllText(Path.Combine(paths.ModelsRoot, "manifest.json"), json);
    }

    /// <summary>Puts a fake installed package (a folder with one file and the tree hash file) where the store looks.</summary>
    public static string FakeInstall(IAppPaths paths, string package = "htdemucs.net.mlpackage", string? tree = null)
    {
        tree ??= "ab12cd34ef56ab78" + new string('0', 48);
        string dir = Path.Combine(paths.ModelsRoot, "htdemucs");
        Directory.CreateDirectory(Path.Combine(dir, package, "Data"));
        File.WriteAllText(Path.Combine(dir, package, "Data", "weights.bin"), "w");
        File.WriteAllText(Path.Combine(dir, package + ".tree.sha256"), tree + "\n");
        return dir;
    }
}
