using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Localization;

namespace StemSplitter.Core.Commands.Handlers;

/// <summary>
/// <c>bench</c>: runs <see cref="BenchmarkRunner"/> on its own copy of the model and writes the JSON report to the
/// given file, to the given folder, or to <c>&lt;data&gt;/bench/</c>. The result also carries the short report a tester
/// sends back (<see cref="BenchmarkShare"/>), which <c>--report &lt;file&gt;</c> writes as one line of JSON.
/// </summary>
public sealed class BenchHandler : CommandHandler<BenchArgs, BenchResult>
{
    private readonly BenchmarkRunner _runner;
    private readonly IAppPaths _paths;
    private readonly IClock _clock;
    private readonly ISystemDetailsProvider _system;
    private readonly BenchmarkShareOptions _share;

    public BenchHandler(BenchmarkRunner runner, IAppPaths paths, IClock clock, ISystemDetailsProvider system, BenchmarkShareOptions share)
        : base(CommandNames.Bench)
    {
        _runner = runner;
        _paths = paths;
        _clock = clock;
        _system = system;
        _share = share;
    }

    protected override async Task<BenchResult> RunAsync(BenchArgs args, CommandContext context)
    {
        string model = string.IsNullOrWhiteSpace(args.Model) ? DefaultManifest.DefaultModelId : args.Model;
        var options = new BenchmarkOptions();
        if (args.Seconds is { } seconds)
        {
            if (seconds < 10) throw new CommandException(CoreText.Get("Bench.ClipTooShort"));
            options = options with { SyntheticClipSeconds = seconds };
        }
        if (args.Runs is { } runs)
        {
            if (runs < 1) throw new CommandException(CoreText.Get("Bench.NeedOneRun"));
            options = options with { WarmRuns = runs };
        }

        string message = CoreText.Format("Bench.Loading", model);
        context.Report(message, 0);
        var progress = new Progress(f => context.Report(f < 0.1 ? message : CoreText.Get("Bench.Measuring"), f));
        var report = await _runner.RunAsync(model, options, ct: context.Ct, progress: progress).ConfigureAwait(false);
        var system = await _system.GetAsync(context.Ct).ConfigureAwait(false);
        var share = BenchmarkShare.From(report, system, _share);

        string path = ReportPath(args.Output, model);
        await WriteAsync(path, report.ToJson(), context.Ct).ConfigureAwait(false);
        string? sharePath = null;
        if (!string.IsNullOrWhiteSpace(args.Report))
        {
            sharePath = Path.GetFullPath(args.Report);
            await WriteAsync(sharePath, share.Report.ToJson() + "\n", context.Ct).ConfigureAwait(false);
        }
        return new BenchResult(report, path, share, sharePath);
    }

    private static async Task WriteAsync(string path, string text, CancellationToken ct)
    {
        string? folder = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(path, text, ct).ConfigureAwait(false);
    }

    /// <summary>Calls back on the reporting thread (no synchronization context capture, unlike <see cref="Progress{T}"/>).</summary>
    private sealed class Progress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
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
