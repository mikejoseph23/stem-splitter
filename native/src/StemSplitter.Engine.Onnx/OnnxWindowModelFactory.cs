using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.ML.OnnxRuntime;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;

namespace StemSplitter.Engine.Onnx;

/// <summary>
/// Builds the <c>onnx</c> engine kind from a manifest entry whose one model file is either the network graph itself
/// (<c>htdemucs.net.onnx</c>, weights inside) or a folder holding it beside its external weights file
/// (<c>htdemucs.net.onnx</c> plus <c>htdemucs.net.weights</c>, the shape the Windows model template builds). Runs where
/// ONNX Runtime's native library ships: the Windows build (DirectML and the CPU provider). Anywhere else
/// <see cref="CheckAsync"/> says why in one sentence.
/// </summary>
public sealed class OnnxWindowModelFactory : IWindowModelFactory
{
    /// <summary>Suffix of the network graph.</summary>
    public const string GraphSuffix = ".onnx";

    private readonly OnnxWindowModelOptions _options;
    private readonly ILoggerFactory _loggers;
    private readonly Lazy<OnnxRuntimeInfo> _runtime;
    private readonly Func<string, OnnxProvider, OnnxWindowModelOptions, InferenceSession> _openSession;
    private readonly TimeProvider _time;

    /// <summary>Builds the factory.</summary>
    public OnnxWindowModelFactory(OnnxWindowModelOptions? options = null, ILoggerFactory? loggers = null)
        : this(options, loggers, OnnxRuntimeInfo.Probe, OnnxSessions.Open, TimeProvider.System) { }

    /// <summary>For tests: <paramref name="probe"/> stands in for loading the runtime and <paramref name="openSession"/> for opening a session.</summary>
    internal OnnxWindowModelFactory(OnnxWindowModelOptions? options, ILoggerFactory? loggers, Func<OnnxRuntimeInfo> probe,
        Func<string, OnnxProvider, OnnxWindowModelOptions, InferenceSession> openSession, TimeProvider time)
    {
        _options = options ?? new OnnxWindowModelOptions();
        _loggers = loggers ?? NullLoggerFactory.Instance;
        _runtime = new Lazy<OnnxRuntimeInfo>(probe);
        _openSession = openSession;
        _time = time;
    }

    /// <inheritdoc />
    public string Kind => OnnxWindowModel.EngineKind;

    /// <summary>What the ONNX Runtime in this process can do (loaded on first use).</summary>
    public OnnxRuntimeInfo Runtime => _runtime.Value;

    /// <summary>The model file of an entry, or null with the reason the entry is not an ONNX model.</summary>
    public static (ModelFileEntry? File, string? Reason) FindModelFile(ModelEntry entry)
    {
        var files = entry.Files.Where(f => f.IsDirectory || f.Name.EndsWith(GraphSuffix, StringComparison.OrdinalIgnoreCase)).ToList();
        return files.Count switch
        {
            1 => (files[0], null),
            0 => (null, $"The manifest entry for {entry.Id} has no {GraphSuffix} file or model folder, so the ONNX engine cannot load it."),
            _ => (null, $"The manifest entry for {entry.Id} lists more than one {GraphSuffix} file or model folder; the ONNX engine loads exactly one."),
        };
    }

    /// <summary>
    /// The installed graph: the file itself, or the one <c>.onnx</c> file inside the model folder. Null with the reason
    /// when it is not there.
    /// </summary>
    public static (string? Path, string? Reason) FindGraph(ModelFileEntry file, string modelDirectory)
    {
        string path = Path.Combine(modelDirectory, file.Name);
        if (!file.IsDirectory)
            return File.Exists(path) ? (path, null) : (null, $"{file.Name} is not installed in {modelDirectory}.");
        if (!Directory.Exists(path)) return (null, $"{file.Name} is not installed in {modelDirectory}.");
        var graphs = Directory.GetFiles(path, "*" + GraphSuffix).Order(StringComparer.Ordinal).ToArray();
        return graphs.Length switch
        {
            1 => (graphs[0], null),
            0 => (null, $"The model folder {file.Name} holds no {GraphSuffix} graph."),
            _ => (null, $"The model folder {file.Name} holds more than one {GraphSuffix} graph."),
        };
    }

    /// <inheritdoc />
    public Task<Capability> CheckAsync(ModelEntry entry, string modelDirectory, CancellationToken ct)
    {
        string? problem = Runtime.Problem;
        if (problem is null)
        {
            var (file, reason) = FindModelFile(entry);
            problem = reason ?? FindGraph(file!, modelDirectory).Reason;
            if (problem is not null && file is not null && reason is null) problem = $"{entry.Id}: {problem}";
        }
        return Task.FromResult(problem is null ? Capability.Yes : Capability.No(problem));
    }

    /// <inheritdoc />
    public IWindowModel Create(ModelEntry entry, string modelDirectory) => Create(entry, modelDirectory, null);

    /// <inheritdoc />
    public IWindowModel Create(ModelEntry entry, string modelDirectory, IProgress<EngineLoadProgress>? progress)
    {
        if (Runtime.Problem is { } problem) throw new EngineException(problem);
        var (file, reason) = FindModelFile(entry);
        if (reason is not null) throw new EngineException(reason);
        var (graph, missing) = FindGraph(file!, modelDirectory);
        if (missing is not null) throw new EngineException($"{entry.Id}: {missing}");
        var descriptor = new ModelDescriptor(entry.Id, entry.Sources, entry.SampleRate, entry.Channels, entry.SegmentSamples, Kind);
        return OnnxWindowModel.Load(new OnnxWindowModel.LoadContext(descriptor, graph!, new OnnxEngineCache(modelDirectory, file!.Sha256),
            _options, Runtime, _openSession, _time, progress, _loggers.CreateLogger<OnnxWindowModel>()));
    }

    /// <inheritdoc />
    public EngineCompute? LastCompute(ModelEntry entry, string modelDirectory)
    {
        var (file, reason) = FindModelFile(entry);
        if (reason is not null) return null;
        var last = new OnnxEngineCache(modelDirectory, file!.Sha256).ReadLastLoad();
        return last is null ? null : new EngineCompute(last.Provider, last.Note);
    }
}
