using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Player;

namespace StemSplitter.Core.Commands.Handlers;

/// <summary>
/// <c>monitor.set</c>. The microphone permission is checked before the input device opens; a refusal is a sentence
/// saying where to turn it on. With no arguments it reports the state and the permission without changing anything.
/// </summary>
public sealed class MonitorSetHandler : CommandHandler<MonitorSetArgs, MonitorSetResult>
{
    private readonly Lazy<IMonitorControl> _monitor;

    public MonitorSetHandler(Lazy<IMonitorControl> monitor) : base(CommandNames.MonitorSet) => _monitor = monitor;

    protected override async Task<MonitorSetResult> RunAsync(MonitorSetArgs args, CommandContext context)
    {
        var monitor = _monitor.Value;
        bool changes = args.On is not null || args.Device is not null || args.GainDb is not null;
        var state = changes
            ? await monitor.SetAsync(new MonitorChange(args.Device, args.On, args.GainDb), context.Ct).ConfigureAwait(false)
            : monitor.Current;
        return new MonitorSetResult(state.Device, state.On, state.GainDb, await monitor.MicrophoneStateAsync().ConfigureAwait(false));
    }
}
