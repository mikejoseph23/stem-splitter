using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Commands.Handlers;

/// <summary>
/// <c>bench</c>: runs <see cref="BenchmarkRunner"/> on its own copy of the model and writes the JSON report to the
/// given file, to the given folder, or to <c>&lt;data&gt;/bench/</c>.
/// </summary>
public sealed class BenchHandler : CommandHandler<BenchArgs, BenchResult>
{
    private readonly BenchmarkRunner _runner;
    private readonly IAppPaths _paths;
    private readonly IClock _clock;

    public BenchHandler(BenchmarkRunner runner, IAppPaths paths, IClock clock) : base(CommandNames.Bench)
    {
        _runner = runner;
        _paths = paths;
        _clock = clock;
    }

    protected override async Task<BenchResult> RunAsync(BenchArgs args, CommandContext context)
    {
        string model = string.IsNullOrWhiteSpace(args.Model) ? DefaultManifest.DefaultModelId : args.Model;
        var options = new BenchmarkOptions();
        if (args.Seconds is { } seconds)
        {
            if (seconds < 10) throw new CommandException("The clip must be at least 10 seconds long.");
            options = options with { SyntheticClipSeconds = seconds };
        }
        if (args.Runs is { } runs)
        {
            if (runs < 1) throw new CommandException("At least one warm chunk must be timed.");
            options = options with { WarmRuns = runs };
        }

        context.Report($"Loading {model} and measuring this machine");
        var report = await _runner.RunAsync(model, options, ct: context.Ct).ConfigureAwait(false);

        string path = ReportPath(args.Output, model);
        string? folder = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(path, report.ToJson(), context.Ct).ConfigureAwait(false);
        return new BenchResult(report, path);
    }

    private string ReportPath(string? output, string model)
    {
        string name = $"bench-{StemExporter.SafeName(model)}-{_clock.UtcNow:yyyyMMdd-HHmmss}.json";
        if (string.IsNullOrWhiteSpace(output)) return Path.Combine(_paths.DataRoot, "bench", name);
        string full = Path.GetFullPath(output);
        bool isFile = full.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && !Directory.Exists(full);
        return isFile ? full : Path.Combine(full, name);
    }
}
