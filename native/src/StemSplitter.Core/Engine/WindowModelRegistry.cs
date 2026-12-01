using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;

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
}

/// <summary>
/// Maps a model id to a running <see cref="IWindowModel"/>: manifest entry, then the factory for its engine kind,
/// after checking the model's files are installed. Asking for a kind nobody registered, or a model that is not
/// installed, gives a readable reason instead of an exception from deep inside an engine.
/// </summary>
public sealed class WindowModelRegistry
{
    private readonly ModelStore _store;
    private readonly Dictionary<string, IWindowModelFactory> _factories;

    /// <summary>Builds the registry over the store and every registered factory.</summary>
    public WindowModelRegistry(ModelStore store, IEnumerable<IWindowModelFactory> factories)
    {
        _store = store;
        _factories = new Dictionary<string, IWindowModelFactory>(StringComparer.Ordinal);
        foreach (var f in factories) _factories[f.Kind] = f; // a later registration replaces an earlier one
    }

    /// <summary>The engine kinds this build can construct.</summary>
    public IReadOnlyCollection<string> Kinds => _factories.Keys;

    /// <summary>The manifest entry for a model, or null with the reason it cannot be found.</summary>
    public async Task<(ModelEntry? Entry, string? Reason)> FindAsync(string modelId, CancellationToken ct = default)
    {
        try
        {
            var manifest = (await _store.LoadManifestAsync(ct).ConfigureAwait(false)).Manifest;
            var entry = manifest.Find(modelId);
            return entry is null ? (null, $"The model \"{modelId}\" is not in the model manifest.") : (entry, null);
        }
        catch (ModelStoreException ex) { return (null, ex.Message); }
    }

    /// <summary>Can this model be run right now? Says why not, in one sentence, when it cannot.</summary>
    public async Task<Capability> CheckAsync(string modelId, CancellationToken ct = default)
    {
        var (entry, reason) = await FindAsync(modelId, ct).ConfigureAwait(false);
        if (entry is null) return Capability.No(reason!);

        if (!_factories.TryGetValue(entry.Engine, out var factory))
            return Capability.No($"This build has no \"{entry.Engine}\" engine, so {entry.Id} cannot run here.");

        var status = _store.Status(entry);
        if (!status.Installed) return Capability.No(status.Reason ?? $"{entry.Id} is not installed.");

        return await factory.CheckAsync(entry, _store.ModelDirectory(entry.Id), ct).ConfigureAwait(false);
    }

    /// <summary>Builds the model. Throws <see cref="EngineException"/> whose message is the reason from <see cref="CheckAsync"/>.</summary>
    public async Task<IWindowModel> CreateAsync(string modelId, CancellationToken ct = default)
    {
        var (entry, reason) = await FindAsync(modelId, ct).ConfigureAwait(false);
        if (entry is null) throw new EngineException(reason!);

        var check = await CheckAsync(modelId, ct).ConfigureAwait(false);
        if (!check.Supported) throw new EngineException(check.Reason ?? $"{modelId} cannot run here.");

        return _factories[entry.Engine].Create(entry, _store.ModelDirectory(entry.Id));
    }
}
