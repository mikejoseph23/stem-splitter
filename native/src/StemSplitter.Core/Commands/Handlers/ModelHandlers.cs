using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Localization;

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
        var consent = await _store.Consent.GetAsync(context.Ct).ConfigureAwait(false);
        var models = statuses.Select(s =>
        {
            var build = s.Entry.Files.FirstOrDefault(f => f.Build is not null)?.Build;
            return new ModelInfo(
                s.Entry.Id,
                s.Entry.Engine,
                s.Entry.Sources,
                s.Installed,
                string.Equals(s.Entry.Id, DefaultManifest.DefaultModelId, StringComparison.Ordinal),
                s.Reason,
                s.Entry.Files.Sum(f => f.Build is { } b ? b.Checkpoint.Size : f.Size),
                s.PartialBytes,
                s.Entry.LicenseNote,
                s.BuildsFromCheckpoint,
                build?.Checkpoint.Url ?? s.Entry.Files.FirstOrDefault(f => !string.IsNullOrEmpty(f.Url))?.Url,
                s.BuildsFromCheckpoint ? consent?.AcceptedUtc : null,
                s.Installed ? _store.InstalledUtc(s.Entry) : null,
                _store.ModelDirectory(s.Entry.Id));
        }).ToList();
        return new ModelsListResult(models, manifest.Source, manifest.Warning);
    }
}

/// <summary>
/// <c>models.install</c>: the one setup flow the app, the CLI and MCP share. A model built from its publisher's checkpoint
/// needs a recorded yes first; <c>accept</c> records it (UTC, with the source), and without one the command answers with
/// the whole notice and fetches nothing. Then it downloads, checks and builds, reporting each step
/// (<see cref="ModelSetupStages"/>), and loads the model (Core ML compiles it for this machine) so the first track
/// starts at once. Store failures come back as plain sentences with their <c>code</c> and the technical <c>detail</c>.
/// Cancelling leaves a partial download in place; the next install resumes it.
/// </summary>
public sealed class ModelsInstallHandler : CommandHandler<ModelsInstallArgs, ModelsInstallResult>
{
    /// <summary>How the overall fraction is shared: download, check, build, then the compile step to the end.</summary>
    private const double DownloadEnd = 0.80, CheckEnd = 0.84, BuildEnd = 0.93;

    private readonly ModelStore _store;
    private readonly IEngineReadiness _engine;

    public ModelsInstallHandler(ModelStore store, IEngineReadiness engine) : base(CommandNames.ModelsInstall)
    {
        _store = store;
        _engine = engine;
    }

    protected override async Task<ModelsInstallResult> RunAsync(ModelsInstallArgs args, CommandContext context)
    {
        string id = Need(args.Id, "A model id");
        var entry = (await _store.LoadManifestAsync(context.Ct).ConfigureAwait(false)).Manifest.Find(id);
        var build = entry?.Files.FirstOrDefault(f => f.Build is not null)?.Build;
        string server = build is null ? CoreText.Get("Model.ServerName.Generic") : ModelSetupNotice.ServerName(build.Checkpoint.Url);

        if (entry is not null && build is not null && (args.Rebuild || !_store.Status(entry).Installed)
            && !await _store.Consent.HasConsentAsync(context.Ct).ConfigureAwait(false))
        {
            if (!args.Accept)
                throw new CommandException(ModelSetupNotice.ConsentRequired(id, build.Checkpoint))
                {
                    Code = ModelSetupNotice.ErrorCode(ModelStoreErrorKind.ConsentRequired),
                };
            await _store.Consent.RecordAsync(build.Checkpoint.Url, context.Ct).ConfigureAwait(false);
        }

        var progress = new SynchronousProgress<ModelInstallProgress>(p => Report(context, p, build is not null, server));
        try
        {
            await _store.InstallAsync(id, args.Rebuild, progress, context.Ct).ConfigureAwait(false);
        }
        catch (ModelStoreException ex) when (ModelSetupNotice.Plain(ex.Kind, server) is { } plain)
        {
            throw new CommandException(plain, ex) { Code = ModelSetupNotice.ErrorCode(ex.Kind), Detail = ex.Message };
        }

        string message = build is null ? CoreText.Format("Model.Install.Installed", id) : CoreText.Format("Model.Install.Built", id, server);
        string? engine = null;
        bool restart = false;
        if (string.Equals(id, DefaultManifest.DefaultModelId, StringComparison.Ordinal))
        {
            try
            {
                // Core ML compiles the model on a Mac; ONNX Runtime has no compile step, only the first load and the measurement.
                context.Report(PlatformWording.Current == PlatformKind.MacOS
                    ? CoreText.Get("Model.Progress.Compiling")
                    : CoreText.Get("Model.Progress.Preparing"), BuildEnd, ModelSetupStages.Compile);
                await _engine.EnsureAsync(context.Ct).ConfigureAwait(false);
                engine = _engine.LoadedEngine;
                restart = build is not null && engine is not null && !string.Equals(engine, entry!.Engine, StringComparison.Ordinal);
                if (restart) message = CoreText.Format("Model.Install.Restart", id, engine);
            }
            catch (EngineException ex)
            {
                message = CoreText.Format("Model.Install.EngineFailed", id, ex.Message);
            }
        }
        return new ModelsInstallResult(id, true, message, engine, restart);
    }

    /// <summary>One store report as a step, a sentence and an overall fraction.</summary>
    private static void Report(CommandContext context, ModelInstallProgress p, bool built, string server)
    {
        if (!built)
        {
            // A plain download: the files share the bar up to where the engine loads.
            double total = Math.Max(1, p.FileCount);
            double within = p.FileTotal > 0 ? Math.Min(1.0, (double)p.FileBytes / p.FileTotal) : 0;
            string text = p.Verifying ? CoreText.Format("Model.Progress.CheckingFile", p.FileName) : CoreText.Format("Model.Progress.DownloadingFile", p.FileName, p.FileIndex + 1, p.FileCount);
            context.Report(text, (p.FileIndex + within) / total * BuildEnd, p.Verifying ? ModelSetupStages.Check : ModelSetupStages.Download);
            return;
        }

        string stage = ModelSetupStages.From(p.Stage);
        switch (p.Stage)
        {
            case ModelInstallStage.Downloading:
                double got = p.FileTotal > 0 ? Math.Min(1.0, (double)p.FileBytes / p.FileTotal) : 0;
                string text = p.FileTotal > 0
                    ? CoreText.Format("Model.Progress.DownloadingOf", server, p.FileBytes / 1e6, p.FileTotal / 1e6)
                    : CoreText.Format("Model.Progress.Downloading", server, p.FileBytes / 1e6);
                context.Report(text, got * DownloadEnd, stage);
                break;
            case ModelInstallStage.Verifying when p.FileTotal > 0:
                context.Report(CoreText.Get("Model.Progress.CheckingFingerprint"), DownloadEnd, stage);
                break;
            case ModelInstallStage.Verifying:
                context.Report(CoreText.Get("Model.Progress.CheckingTemplate"), (DownloadEnd + CheckEnd) / 2, stage);
                break;
            case ModelInstallStage.Building:
                // The build's size is not known up front (htdemucs writes about 210 MB), so the bar eases towards the
                // finishing step rather than standing still.
                double written = p.FileTotal > 0 ? Math.Min(1.0, (double)p.FileBytes / p.FileTotal) : 1 - Math.Exp(-p.FileBytes / 100e6);
                double finishing = (CheckEnd + BuildEnd) / 2;
                context.Report(CoreText.Format("Model.Progress.Building", p.FileBytes / 1e6),
                    CheckEnd + written * (finishing - CheckEnd - 0.005), stage);
                break;
            default:
                context.Report(CoreText.Get("Model.Progress.CheckingBuilt"), (CheckEnd + BuildEnd) / 2, stage);
                break;
        }
    }

    /// <summary>Reports on the calling thread, so progress arrives in order.</summary>
    private sealed class SynchronousProgress<T> : IProgress<T>
    {
        private readonly Action<T> _handler;

        public SynchronousProgress(Action<T> handler) => _handler = handler;

        public void Report(T value) => _handler(value);
    }
}
