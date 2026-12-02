using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Recording;

namespace StemSplitter.Core.Commands.Handlers;

/// <summary><c>record.start</c>.</summary>
public sealed class RecordStartHandler : CommandHandler<RecordStartArgs, RecordResult>
{
    private readonly Lazy<IRecordingControl> _recording;

    public RecordStartHandler(Lazy<IRecordingControl> recording) : base(CommandNames.RecordStart) => _recording = recording;

    protected override Task<RecordResult> RunAsync(RecordStartArgs args, CommandContext context)
    {
        string path = _recording.Value.Start(args.Label, args.LatencyMs);
        return Task.FromResult(new RecordResult(path));
    }
}

/// <summary><c>record.stop</c>: returns the path of the finished file.</summary>
public sealed class RecordStopHandler : CommandHandler<RecordStopArgs, RecordResult>
{
    private readonly Lazy<IRecordingControl> _recording;

    public RecordStopHandler(Lazy<IRecordingControl> recording) : base(CommandNames.RecordStop) => _recording = recording;

    protected override async Task<RecordResult> RunAsync(RecordStopArgs args, CommandContext context)
    {
        var stopped = await _recording.Value.StopAsync(args.Mp3, args.Reveal, context.Ct).ConfigureAwait(false);
        var r = stopped.Result;
        return new RecordResult(
            r.Path,
            Math.Round(r.Seconds, 3),
            stopped.Mp3Path,
            r.Aligned,
            Math.Round(r.ShiftSeconds * 1000, 1),
            stopped.Warnings.Count == 0 ? null : stopped.Warnings);
    }
}
