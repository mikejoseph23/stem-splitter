using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Localization;

namespace StemSplitter.Core.Engine;

/// <summary>
/// Knows how to build one kind of <see cref="IWindowModel"/> (<c>python</c>, or the native route's id). Factories are
/// registered in the composition root; the registry picks one by the <c>engine</c> field of a manifest entry.
/// </summary>
public interface IWindowModelFactory
{
    /// <summary>The engine kind this factory builds; matches <see cref="ModelEntry.Engine"/>.</summary>
    string Kind { get; }

    /// <summary>
    /// Whether the engine can run here, beyond the model files being installed (the registry checks those first).
    /// A reason is one sentence a user can read.
    /// </summary>
    Task<Capability> CheckAsync(ModelEntry entry, string modelDirectory, CancellationToken ct);

    /// <summary>Builds the model. May take seconds (the model loads). Throws <see cref="EngineException"/> with a readable message.</summary>
    IWindowModel Create(ModelEntry entry, string modelDirectory);

    /// <summary>
    /// Builds the model and reports the slow steps (a first-ever compile, the load, a warm-up window) to
    /// <paramref name="progress"/>. Engines with nothing worth reporting keep this default.
    /// </summary>
    IWindowModel Create(ModelEntry entry, string modelDirectory, IProgress<EngineLoadProgress>? progress) => Create(entry, modelDirectory);

    /// <summary>
    /// Where this engine computed the last time it loaded the model on this machine, without loading it (for
    /// <c>doctor</c> in a process that has not loaded the model). Null when the engine keeps no such record or has not
    /// loaded the model yet.
    /// </summary>
    EngineCompute? LastCompute(ModelEntry entry, string modelDirectory) => null;
}

/// <summary>A step of loading an engine.</summary>
public enum EngineLoadStage
{
    /// <summary>Preparing the model for this machine. Happens once per model file (Core ML's compile).</summary>
    Compiling,

    /// <summary>Loading the model into memory.</summary>
    Loading,

    /// <summary>Running one window so the first real window is not the slow one.</summary>
    WarmingUp,

    /// <summary>Ready to separate.</summary>
    Ready,
}

/// <summary>Where an engine load has got to.</summary>
/// <param name="ModelId">The model being loaded.</param>
/// <param name="EngineKind">Its engine kind.</param>
/// <param name="Stage">The step that is starting (or <see cref="EngineLoadStage.Ready"/>).</param>
/// <param name="Message">One sentence for a status line.</param>
public sealed record EngineLoadProgress(string ModelId, string EngineKind, EngineLoadStage Stage, string Message)
{
    /// <summary>With <see cref="EngineLoadStage.Ready"/>: where the loaded engine computes, when it says (see <see cref="IDescribesCompute"/>).</summary>
    public EngineCompute? Compute { get; init; }
}

/// <summary>
/// The latest <see cref="EngineLoadProgress"/> of the engine the app runs, for a status line or a splash. One instance
/// per host; the engine reports into it while it loads.
/// </summary>
public sealed class EngineLoadMonitor : IProgress<EngineLoadProgress>
{
    private readonly ILogger _logger;
    private EngineLoadProgress? _latest;

    /// <summary>Builds the monitor.</summary>
    public EngineLoadMonitor(ILogger<EngineLoadMonitor>? logger = null) => _logger = logger ?? NullLogger<EngineLoadMonitor>.Instance;

    /// <summary>The last step reported, or null before any load.</summary>
    public EngineLoadProgress? Latest => Volatile.Read(ref _latest);

    /// <summary>Raised on the loading thread for every step.</summary>
    public event EventHandler<EngineLoadProgress>? Changed;

    /// <inheritdoc />
    public void Report(EngineLoadProgress value)
    {
        Volatile.Write(ref _latest, value);
        _logger.LogInformation("Engine {Engine}/{Model}: {Stage}", value.EngineKind, value.ModelId, value.Stage);
        Changed?.Invoke(this, value);
    }
}

/// <summary>How the registry chooses an engine.</summary>
/// <param name="ForcedEngine">
/// Run this engine kind whatever the manifest prefers (the <c>STEM_ENGINE</c> variable, read by the composition
/// root). Null or empty: the manifest decides.
/// </param>
/// <param name="FallbackEngine">
/// When the manifest's engine for a model cannot run here (not installed, not built for this OS, refused by its
/// check), run this kind instead. It must need no files: in practice <c>python</c>. Null: no fallback, the reason is
/// returned as is.
/// </param>
public sealed record WindowModelRegistryOptions(string? ForcedEngine = null, string? FallbackEngine = null)
{
    /// <summary>The environment variable that forces an engine kind, such as <c>STEM_ENGINE=python</c>.</summary>
    public const string EngineEnvironmentVariable = "STEM_ENGINE";
}

/// <summary>The engine the registry picked for a model.</summary>
/// <param name="Entry">The entry to build from (for a fallback, the manifest entry with the fallback's engine and no files), or null.</param>
/// <param name="Capability">Whether it can run; the reason when it cannot.</param>
/// <param name="FallbackReason">Set when <paramref name="Entry"/> is the fallback: why the preferred engine was passed over.</param>
public sealed record EngineChoice(ModelEntry? Entry, Capability Capability, string? FallbackReason = null)
{
    /// <summary>Nothing runs the model because it isn't set up, and setting it up is what helps.</summary>
    public bool IsNotSetUp { get; init; }

    /// <summary>With <see cref="IsNotSetUp"/>: why the fallback engine can't stand in, for developers. Not in <see cref="Capability"/>, which people read.</summary>
    public string? FallbackProblem { get; init; }
}

/// <summary>
/// Maps a model id to a running <see cref="IWindowModel"/>: manifest entry, then the factory for its engine kind,
/// after checking the model's files are installed. Asking for a kind nobody registered, or a model that is not
/// installed, gives a readable reason instead of an exception from deep inside an engine.
/// </summary>
/// <remarks>
/// The manifest holds one entry per model id, naming the engine that model prefers (the native export replaces the
/// <c>python</c> entry of <c>htdemucs</c> with a <c>coreml</c> one). With <see cref="WindowModelRegistryOptions.FallbackEngine"/>
/// set, a model whose preferred engine cannot run here runs on the fallback instead, and
/// <see cref="WindowModelRegistryOptions.ForcedEngine"/> picks an engine outright.
/// </remarks>
public sealed class WindowModelRegistry
{
    private readonly ModelStore _store;
    private readonly Dictionary<string, IWindowModelFactory> _factories;
    private readonly WindowModelRegistryOptions _options;
    private readonly ILogger _logger;

    /// <summary>Builds the registry over the store and every registered factory.</summary>
    public WindowModelRegistry(ModelStore store, IEnumerable<IWindowModelFactory> factories)
        : this(store, factories, null, null) { }

    /// <summary>Builds the registry with a choice policy (forced engine, fallback).</summary>
    public WindowModelRegistry(ModelStore store, IEnumerable<IWindowModelFactory> factories, WindowModelRegistryOptions? options,
        ILogger<WindowModelRegistry>? logger = null)
    {
        _store = store;
        _options = options ?? new WindowModelRegistryOptions();
        _logger = logger ?? NullLogger<WindowModelRegistry>.Instance;
        _factories = new Dictionary<string, IWindowModelFactory>(StringComparer.Ordinal);
        foreach (var f in factories) _factories[f.Kind] = f; // a later registration replaces an earlier one
    }

    /// <summary>The engine kinds this build can construct.</summary>
    public IReadOnlyCollection<string> Kinds => _factories.Keys;

    /// <summary>The choice policy.</summary>
    public WindowModelRegistryOptions Options => _options;

    /// <summary>The manifest entry for a model, or null with the reason it cannot be found.</summary>
    public async Task<(ModelEntry? Entry, string? Reason)> FindAsync(string modelId, CancellationToken ct = default)
    {
        try
        {
            var manifest = (await _store.LoadManifestAsync(ct).ConfigureAwait(false)).Manifest;
            var entry = manifest.Find(modelId);
            return entry is null ? (null, CoreText.Format("Engine.NotInManifest", modelId)) : (entry, null);
        }
        catch (ModelStoreException ex) { return (null, ex.Message); }
    }

    /// <summary>
    /// Picks the engine for a model: the forced kind if one is set, else the manifest's kind if it can run, else the
    /// fallback kind if one is set and can run. Never throws for a missing engine or model; the reason is in the result.
    /// </summary>
    public async Task<EngineChoice> ChooseAsync(string modelId, CancellationToken ct = default)
    {
        var (entry, reason) = await FindAsync(modelId, ct).ConfigureAwait(false);
        if (entry is null) return new EngineChoice(null, Capability.No(reason!));

        string? forced = string.IsNullOrWhiteSpace(_options.ForcedEngine) ? null : _options.ForcedEngine.Trim();
        if (forced is not null && !string.Equals(forced, entry.Engine, StringComparison.Ordinal))
        {
            if (!string.Equals(forced, _options.FallbackEngine, StringComparison.Ordinal))
                return new EngineChoice(null, Capability.No(
                    $"{WindowModelRegistryOptions.EngineEnvironmentVariable} asks for the \"{forced}\" engine, but the manifest runs {entry.Id} on \"{entry.Engine}\"."));
            var forcedEntry = AsFallback(entry, forced);
            return new EngineChoice(forcedEntry, await CheckEntryAsync(forcedEntry, ct).ConfigureAwait(false),
                $"{WindowModelRegistryOptions.EngineEnvironmentVariable}={forced} forces it.");
        }

        var preferred = await CheckEntryAsync(entry, ct).ConfigureAwait(false);
        if (preferred.Supported || forced is not null) return new EngineChoice(entry, preferred);

        string? fallback = _options.FallbackEngine;
        if (string.IsNullOrEmpty(fallback) || string.Equals(fallback, entry.Engine, StringComparison.Ordinal)
            || !_factories.ContainsKey(fallback))
            return new EngineChoice(entry, preferred) { IsNotSetUp = IsNotSetUp(entry) };

        var fallbackEntry = AsFallback(entry, fallback);
        var check = await CheckEntryAsync(fallbackEntry, ct).ConfigureAwait(false);
        if (!check.Supported && IsNotSetUp(entry))
            return new EngineChoice(entry, preferred) { IsNotSetUp = true, FallbackProblem = CoreText.Format("Engine.FallbackFailed", preferred.Reason, fallback, check.Reason) };
        if (!check.Supported)
            return new EngineChoice(entry, Capability.No(CoreText.Format("Engine.FallbackFailed", preferred.Reason, fallback, check.Reason)));
        return new EngineChoice(fallbackEntry, check, preferred.Reason);
    }

    /// <summary>Can this model be run right now (on whichever engine <see cref="ChooseAsync"/> picks)? Says why not, in one sentence, when it cannot.</summary>
    public async Task<Capability> CheckAsync(string modelId, CancellationToken ct = default) =>
        (await ChooseAsync(modelId, ct).ConfigureAwait(false)).Capability;

    /// <summary>Builds the model. Throws <see cref="EngineException"/> whose message is the reason from <see cref="CheckAsync"/>.</summary>
    public Task<IWindowModel> CreateAsync(string modelId, CancellationToken ct = default) => CreateAsync(modelId, null, ct);

    /// <summary>
    /// Builds the model on the engine <see cref="ChooseAsync"/> picks, reporting slow load steps to
    /// <paramref name="progress"/>. Throws <see cref="EngineException"/> with the readable reason when nothing can run it.
    /// </summary>
    public async Task<IWindowModel> CreateAsync(string modelId, IProgress<EngineLoadProgress>? progress, CancellationToken ct = default)
    {
        var choice = await ChooseAsync(modelId, ct).ConfigureAwait(false);
        if (choice.IsNotSetUp)
        {
            var status = _store.Status(choice.Entry!);
            _logger.LogWarning("{Model} is not set up for the {Engine} engine ({PartialBytes} bytes of its download are here), and no fallback engine can run it: {Reason}",
                choice.Entry!.Id, choice.Entry.Engine, status.PartialBytes, choice.FallbackProblem ?? choice.Capability.Reason);
            throw EngineException.ModelNotSetUp(choice.FallbackProblem ?? choice.Capability.Reason);
        }
        if (choice.Entry is null || !choice.Capability.Supported)
            throw new EngineException(choice.Capability.Reason ?? CoreText.Format("Engine.CannotRun", modelId));

        var entry = choice.Entry;
        if (choice.FallbackReason is not null)
            _logger.LogInformation("Running {Model} on the {Engine} engine: {Reason}", entry.Id, entry.Engine, choice.FallbackReason);
        return _factories[entry.Engine].Create(entry, _store.ModelDirectory(entry.Id), progress);
    }

    /// <summary>
    /// Where the chosen engine computed the last time it loaded this model on this machine (<see cref="IWindowModelFactory.LastCompute"/>),
    /// or null when it keeps no record, has not loaded it, or nothing can run it.
    /// </summary>
    public EngineCompute? LastCompute(EngineChoice choice)
    {
        if (choice.Entry is not { } entry || !choice.Capability.Supported || !_factories.TryGetValue(entry.Engine, out var factory)) return null;
        try { return factory.LastCompute(entry, _store.ModelDirectory(entry.Id)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>This build has the model's engine, and only the model's files are missing or incomplete.</summary>
    private bool IsNotSetUp(ModelEntry entry) => _factories.ContainsKey(entry.Engine) && !_store.Status(entry).Installed;

    private async Task<Capability> CheckEntryAsync(ModelEntry entry, CancellationToken ct)
    {
        if (!_factories.TryGetValue(entry.Engine, out var factory))
            return Capability.No(CoreText.Format("Engine.NotInBuild", entry.Engine, entry.Id));

        var status = _store.Status(entry);
        if (!status.Installed) return Capability.No(status.Reason ?? CoreText.Format("Engine.NotInstalled", entry.Id));

        return await factory.CheckAsync(entry, _store.ModelDirectory(entry.Id), ct).ConfigureAwait(false);
    }

    /// <summary>The same model on another engine that needs no files (the fallback and forced kinds).</summary>
    private static ModelEntry AsFallback(ModelEntry entry, string kind) =>
        entry with { Engine = kind, Files = Array.Empty<ModelFileEntry>() };
}
