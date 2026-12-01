using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Models;

namespace StemSplitter.Core.Commands.Handlers;

/// <summary><c>models.list</c>.</summary>
public sealed class ModelsListHandler : CommandHandler<NoArgs, ModelsListResult>
{
    private readonly ModelStore _store;

    public ModelsListHandler(ModelStore store) : base(CommandNames.ModelsList) => _store = store;

    protected override async Task<ModelsListResult> RunAsync(NoArgs args, CommandContext context)
    {
        var manifest = await _store.LoadManifestAsync(context.Ct).ConfigureAwait(false);
        var statuses = await _store.ListAsync(context.Ct).ConfigureAwait(false);
        var models = statuses.Select(s => new ModelInfo(
            s.Entry.Id,
            s.Entry.Engine,
            s.Entry.Sources,
            s.Installed,
            string.Equals(s.Entry.Id, DefaultManifest.DefaultModelId, StringComparison.Ordinal),
            s.Reason,
            s.Entry.Files.Sum(f => f.Size),
            s.PartialBytes,
            s.Entry.LicenseNote)).ToList();
        return new ModelsListResult(models, manifest.Source, manifest.Warning);
    }
}

/// <summary><c>models.install</c>: downloads, verifies, then gets the engine going so the first track starts at once.</summary>
public sealed class ModelsInstallHandler : CommandHandler<IdArgs, ModelsInstallResult>
{
    private readonly ModelStore _store;
    private readonly IEngineReadiness _engine;

    public ModelsInstallHandler(ModelStore store, IEngineReadiness engine) : base(CommandNames.ModelsInstall)
    {
        _store = store;
        _engine = engine;
    }

    protected override async Task<ModelsInstallResult> RunAsync(IdArgs args, CommandContext context)
    {
        string id = Need(args.Id, "A model id");
        var progress = new SynchronousProgress<ModelInstallProgress>(p =>
        {
            double total = Math.Max(1, p.FileCount);
            double within = p.FileTotal > 0 ? Math.Min(1.0, (double)p.FileBytes / p.FileTotal) : 0;
            string message = p.Verifying
                ? $"Checking {p.FileName}"
                : $"Downloading {p.FileName} ({p.FileIndex + 1} of {p.FileCount})";
            context.Report(message, (p.FileIndex + within) / total);
        });
        await _store.InstallAsync(id, progress, context.Ct).ConfigureAwait(false);

        string message2 = $"{id} is installed.";
        if (string.Equals(id, DefaultManifest.DefaultModelId, StringComparison.Ordinal))
        {
            try
            {
                context.Report("Loading the model and measuring this machine");
                await _engine.EnsureAsync(context.Ct).ConfigureAwait(false);
            }
            catch (EngineException ex)
            {
                message2 = $"{id} is installed, but the engine could not start: {ex.Message}";
            }
        }
        return new ModelsInstallResult(id, true, message2);
    }

    /// <summary>Reports on the calling thread, so progress arrives in order.</summary>
    private sealed class SynchronousProgress<T> : IProgress<T>
    {
        private readonly Action<T> _handler;

        public SynchronousProgress(Action<T> handler) => _handler = handler;

        public void Report(T value) => _handler(value);
    }
}
