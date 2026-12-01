using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;

namespace StemSplitter.Engine.Native;

/// <summary>
/// Builds the <c>coreml</c> engine kind from a manifest entry whose files include one <c>.mlpackage</c> directory
/// (delivered as a zip, unpacked by the model store). Runs only on macOS 15 or later on Apple Silicon with
/// <c>libstemmodel</c> built; anywhere else <see cref="CheckAsync"/> says why in one sentence, and the registry falls
/// back to the Python engine.
/// </summary>
public sealed class NativeWindowModelFactory : IWindowModelFactory
{
    /// <summary>Suffix of the Core ML package in a manifest entry's files.</summary>
    public const string PackageSuffix = ".mlpackage";

    private readonly NativeWindowModelOptions _options;
    private readonly ILoggerFactory _loggers;
    private readonly Func<string?> _probe;

    /// <summary>Builds the factory.</summary>
    public NativeWindowModelFactory(NativeWindowModelOptions? options = null, ILoggerFactory? loggers = null)
        : this(options, loggers, CoreMLInterop.Probe) { }

    /// <summary>For tests: <paramref name="probe"/> stands in for loading the shim (null means it loads).</summary>
    internal NativeWindowModelFactory(NativeWindowModelOptions? options, ILoggerFactory? loggers, Func<string?> probe)
    {
        _options = options ?? new NativeWindowModelOptions();
        _loggers = loggers ?? NullLoggerFactory.Instance;
        _probe = probe;
    }

    /// <inheritdoc />
    public string Kind => NativeWindowModel.EngineKind;

    /// <summary>Whether this OS and machine can run Core ML ML Programs at all (macOS 15+, Apple Silicon). Null when they can.</summary>
    public static string? PlatformProblem()
    {
        if (!OperatingSystem.IsMacOS()) return "The Core ML engine runs only on macOS.";
        if (RuntimeInformation.ProcessArchitecture != Architecture.Arm64) return "The Core ML engine needs an Apple Silicon Mac.";
        if (!OperatingSystem.IsMacOSVersionAtLeast(15)) return "The Core ML engine needs macOS 15 or later.";
        return null;
    }

    /// <summary>The package file of an entry, or null with the reason the entry is not a Core ML model.</summary>
    public static (ModelFileEntry? File, string? Reason) FindPackage(ModelEntry entry)
    {
        var packages = entry.Files.Where(f => f.Name.EndsWith(PackageSuffix, StringComparison.OrdinalIgnoreCase)).ToList();
        return packages.Count switch
        {
            1 => (packages[0], null),
            0 => (null, $"The manifest entry for {entry.Id} has no {PackageSuffix} file, so the Core ML engine cannot load it."),
            _ => (null, $"The manifest entry for {entry.Id} lists more than one {PackageSuffix}; the Core ML engine loads exactly one."),
        };
    }

    /// <inheritdoc />
    public Task<Capability> CheckAsync(ModelEntry entry, string modelDirectory, CancellationToken ct)
    {
        string? problem = PlatformProblem() ?? _probe() ?? FindPackage(entry).Reason;
        if (problem is null)
        {
            var (file, _) = FindPackage(entry);
            if (!Directory.Exists(Path.Combine(modelDirectory, file!.Name)))
                problem = $"{entry.Id}: {file.Name} is not installed in {modelDirectory}.";
        }
        return Task.FromResult(problem is null ? Capability.Yes : Capability.No(problem));
    }

    /// <inheritdoc />
    public IWindowModel Create(ModelEntry entry, string modelDirectory) => Create(entry, modelDirectory, null);

    /// <inheritdoc />
    public IWindowModel Create(ModelEntry entry, string modelDirectory, IProgress<EngineLoadProgress>? progress)
    {
        string? problem = PlatformProblem() ?? FindPackage(entry).Reason;
        if (problem is not null) throw new EngineException(problem);
        var (file, _) = FindPackage(entry);
        var descriptor = new ModelDescriptor(entry.Id, entry.Sources, entry.SampleRate, entry.Channels, entry.SegmentSamples, Kind);
        var cache = new CoreMLCompileCache(modelDirectory, file!.Name);
        return NativeWindowModel.Load(descriptor, cache, _options, progress, _loggers.CreateLogger<NativeWindowModel>());
    }
}
