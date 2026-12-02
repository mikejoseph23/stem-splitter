using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Jobs;
using StemSplitter.Core.Library;
using StemSplitter.Core.Models;

namespace StemSplitter.Core.Commands.Handlers;

/// <summary>
/// <c>split</c>: registers the file with the job manager, waits for every chunk, and writes the stems. In a process
/// that only runs batch commands the job worker is started here; in a running host it is already going. If the caller
/// gives up (Ctrl-C, a dropped connection) the wait stops and the track stays in the library, separated as far as it got.
/// </summary>
public sealed class SplitHandler : CommandHandler<SplitArgs, SplitResult>
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    private readonly Lazy<JobManager> _jobs;
    private readonly StemLibrary _library;
    private readonly StemExporter _exporter;

    public SplitHandler(Lazy<JobManager> jobs, StemLibrary library, StemExporter exporter) : base(CommandNames.Split)
    {
        _jobs = jobs;
        _library = library;
        _exporter = exporter;
    }

    protected override async Task<SplitResult> RunAsync(SplitArgs args, CommandContext context)
    {
        string input = Path.GetFullPath(Need(args.Input, "An input file"));
        if (!File.Exists(input)) throw new CommandException($"There is no file at {input}.");
        if (!string.IsNullOrWhiteSpace(args.Model) && !string.Equals(args.Model, DefaultManifest.DefaultModelId, StringComparison.Ordinal))
            throw new CommandException(
                $"The model \"{args.Model}\" cannot be used here: this version separates with {DefaultManifest.DefaultModelId}. " +
                "Run `stem-splitter models list` to see what is installed.");

        var jobs = _jobs.Value;
        if (jobs.IsPaused)
            throw new CommandException("A live capture is using the model, so a file cannot be split now. Stop it with `stem-splitter capture stop`, then split the file.");
        jobs.Start();
        context.Report($"Reading {Path.GetFileName(input)}");
        var info = await jobs.SubmitAsync(input).WaitAsync(context.Ct).ConfigureAwait(false);

        await WaitUntilCompleteAsync(jobs, info.Id, context).ConfigureAwait(false);

        var files = _exporter.Export(info.Id, args.OutputDir ?? "output", FileNames.Stem(input), args.Mp3, null, context);
        string folder = Path.GetDirectoryName(files[0])!;
        return new SplitResult(info.Id, info.Title, folder, files);
    }

    private async Task WaitUntilCompleteAsync(JobManager jobs, string id, CommandContext context)
    {
        bool resumed = false;
        while (true)
        {
            context.Ct.ThrowIfCancellationRequested();
            var current = _library.TryInfo(id) ?? throw new CommandException("The track was removed from the library while it was being split.");
            if (current.Complete) return;

            var status = jobs.Status(id);
            if (status.State == JobState.Error) throw new CommandException(status.Error ?? "The track could not be separated.");
            if (status.State is JobState.Idle or JobState.Unknown)
            {
                // No job any more and not complete: pick it up again once; a second time means something else is wrong.
                if (resumed) throw new CommandException("The track stopped being separated before it was finished.");
                resumed = true;
                jobs.Resume(id);
            }

            double fraction = current.NumChunks == 0 ? 0 : (double)current.ReadyCount / current.NumChunks;
            context.Report($"Separating ({current.ReadyCount} of {current.NumChunks} parts)", fraction);
            await Task.Delay(PollInterval, context.Ct).ConfigureAwait(false);
        }
    }
}

/// <summary><c>export</c>: stems of a finished library track as files.</summary>
public sealed class ExportHandler : CommandHandler<ExportArgs, SplitResult>
{
    private readonly StemLibrary _library;
    private readonly StemExporter _exporter;

    public ExportHandler(StemLibrary library, StemExporter exporter) : base(CommandNames.Export)
    {
        _library = library;
        _exporter = exporter;
    }

    protected override Task<SplitResult> RunAsync(ExportArgs args, CommandContext context)
    {
        string id = Need(args.Id, "A track id");
        var info = _library.TryInfo(id) ?? throw new CommandException($"There is no track \"{id}\" in the library. Run `stem-splitter library list` to see them.");
        if (!info.Complete)
            throw new CommandException($"\"{info.Title}\" is only {info.ReadyCount} of {info.NumChunks} parts separated. Let it finish in the app, or run `stem-splitter split` on the file.");
        var files = _exporter.Export(id, args.OutputDir ?? "output", info.Title, args.Mp3, args.Stem, context);
        return Task.FromResult(new SplitResult(id, info.Title, Path.GetDirectoryName(files[0])!, files));
    }
}
