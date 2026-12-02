using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Library;
using StemSplitter.Core.Live;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;

namespace StemSplitter.Core.Commands.Handlers;

/// <summary><c>capture.sources</c>: what can be captured, what is supported here, and the permission states.</summary>
public sealed class CaptureSourcesHandler : CommandHandler<NoArgs, CaptureSourcesResult>
{
    private readonly Lazy<ICaptureControl> _capture;

    public CaptureSourcesHandler(Lazy<ICaptureControl> capture) : base(CommandNames.CaptureSources) => _capture = capture;

    protected override async Task<CaptureSourcesResult> RunAsync(NoArgs args, CommandContext context)
    {
        var info = await _capture.Value.SourcesAsync(context.Ct).ConfigureAwait(false);
        return new CaptureSourcesResult(
            info.Targets.Select(t => new CaptureSourceInfo(CaptureWire.Kind(t.Kind), t.Id, t.DisplayName)).ToList(),
            ToInfo(info.App),
            ToInfo(info.System),
            ToInfo(info.Input),
            InputMonitor.Name(info.SystemAudioPermission),
            InputMonitor.Name(info.MicrophonePermission),
            info.TierRefusal);
    }

    private static CapabilityInfo ToInfo(Capability c) => new(c.Supported, c.Reason);
}

/// <summary>
/// <c>capture.start</c>: starts a live session on an app, the system, an input device, or (<c>--simulate</c>) a file
/// played as if it were captured. The player switches to live mode and stops whatever it was playing.
/// </summary>
public sealed class CaptureStartHandler : CommandHandler<CaptureStartArgs, CaptureStartResult>
{
    private readonly Lazy<ICaptureControl> _capture;

    public CaptureStartHandler(Lazy<ICaptureControl> capture) : base(CommandNames.CaptureStart) => _capture = capture;

    protected override async Task<CaptureStartResult> RunAsync(CaptureStartArgs args, CommandContext context)
    {
        var request = Parse(args);
        context.Report(request.SimulatePath is not null ? "Starting the simulated capture" : "Starting the capture");
        var started = await _capture.Value.StartAsync(request, context.Ct).ConfigureAwait(false);
        return new CaptureStartResult(started.Source, started.Kind, Math.Round(started.DelaySeconds, 3), started.KeepingStems, started.SourceMuted);
    }

    /// <summary>The one thing to capture, from whichever of the arguments was given.</summary>
    internal static CaptureRequest Parse(CaptureStartArgs a)
    {
        int given = new[] { a.App is not null, a.System, a.Input is not null, a.Simulate is not null, a.Kind is not null }.Count(x => x);
        if (given == 0) throw new CommandException("Say what to capture: --app <name>, --system, --input <device> or --simulate <file>.");
        if (given > 1) throw new CommandException("Capture one thing at a time: give only one of --app, --system, --input and --simulate.");

        if (a.Simulate is { } file) return new CaptureRequest(null, SimulatePath: Path.GetFullPath(file), KeepStems: a.KeepStems);
        if (a.System) return new CaptureRequest(CaptureKind.System, KeepStems: a.KeepStems);
        if (a.App is { } app) return new CaptureRequest(CaptureKind.App, Name: Need(app, "An app name"), KeepStems: a.KeepStems);
        if (a.Input is { } input) return new CaptureRequest(CaptureKind.InputDevice, Name: Need(input, "An input device"), KeepStems: a.KeepStems);

        var kind = CaptureWire.ParseKind(a.Kind!);
        return new CaptureRequest(kind, Id: a.Id, Name: null, KeepStems: a.KeepStems);
    }
}

/// <summary><c>capture.stop</c>: ends the session, keeps it when it keeps its stems, and returns to the file track that was open.</summary>
public sealed class CaptureStopHandler : CommandHandler<NoArgs, CaptureStopResult>
{
    private readonly Lazy<ICaptureControl> _capture;
    private readonly StemLibrary _library;

    public CaptureStopHandler(Lazy<ICaptureControl> capture, StemLibrary library) : base(CommandNames.CaptureStop)
    {
        _capture = capture;
        _library = library;
    }

    protected override async Task<CaptureStopResult> RunAsync(NoArgs args, CommandContext context)
    {
        context.Report("Stopping the capture");
        var stopped = await _capture.Value.StopAsync(context.Ct).ConfigureAwait(false);
        return new CaptureStopResult(
            stopped.Source,
            Math.Round(stopped.SecondsCaptured, 3),
            stopped.LateWindows,
            stopped.Kept is { } kept ? CommandWire.Track(kept, _library.LastUsed(kept.Id)) : null,
            stopped.RestoredTrack);
    }
}

/// <summary>The words the capture commands use for a kind of source.</summary>
internal static class CaptureWire
{
    public static string Kind(CaptureKind kind) => kind switch
    {
        CaptureKind.App => "app",
        CaptureKind.System => "system",
        _ => "input",
    };

    public static CaptureKind ParseKind(string text) => text.ToLowerInvariant() switch
    {
        "app" => CaptureKind.App,
        "system" => CaptureKind.System,
        "input" => CaptureKind.InputDevice,
        var other => throw new CommandException($"\"{other}\" is not a kind of source. Use app, system or input."),
    };
}
