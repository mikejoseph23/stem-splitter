using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Localization;

namespace StemSplitter.Engine.Native;

/// <summary>
/// Builds the <c>coreml</c> engine kind from a manifest entry whose files include one <c>.mlpackage</c> directory
/// (delivered as a zip, unpacked by the model store). Runs on macOS 14 or later, on Apple Silicon or Intel, with
/// <c>libstemmodel</c> built for that architecture; anywhere else <see cref="CheckAsync"/> says why in one sentence, and
/// the registry falls back to the Python engine. Which package suits which macOS is the manifest's business (an entry
/// can carry a macOS range); a 2017 Intel iMac with a Radeon ran the macOS 15 package at 3.4x realtime (M23).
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

    /// <summary>The oldest macOS the engine runs on: the Sonoma model is an iOS 17 opset ML Program.</summary>
    public const int MinimumMacOS = 14;

    /// <summary>Whether this OS and machine can run the Core ML engine at all (macOS 14+, Apple Silicon or Intel). Null when they can.</summary>
    public static string? PlatformProblem() => PlatformProblem(
        OperatingSystem.IsMacOS(), RuntimeInformation.ProcessArchitecture, OperatingSystem.IsMacOSVersionAtLeast(MinimumMacOS));

    /// <summary>The rule behind <see cref="PlatformProblem()"/>, for tests.</summary>
    internal static string? PlatformProblem(bool isMacOS, Architecture architecture, bool atLeastMinimumMacOS)
    {
        if (!isMacOS) return CoreText.Get("Engine.CoreML.OnlyMac");
        if (architecture is not (Architecture.Arm64 or Architecture.X64)) return CoreText.Format("Engine.CoreML.Architecture", architecture);
        if (!atLeastMinimumMacOS) return CoreText.Format("Engine.CoreML.NeedsVersion", MinimumMacOS);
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
                problem = CoreText.Format("Engine.FileNotInstalled", entry.Id, file.Name, modelDirectory);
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
