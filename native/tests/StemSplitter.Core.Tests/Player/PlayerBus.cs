using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Handlers;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Player;
using StemSplitter.Core.Tempo;

namespace StemSplitter.Core.Tests;

/// <summary>
/// The player commands on a real <see cref="LocalCommandBus"/> over a <see cref="PlayerRig"/>: arguments go in as JSON and
/// results come back as JSON, as they do from the CLI, MCP and the app, with the handlers the host registers.
/// </summary>
internal sealed class PlayerBus
{
    private readonly LocalCommandBus _bus;

    public PlayerBus(PlayerRig rig)
    {
        var player = new Lazy<IPlayer>(() => rig.Player);
        _bus = new LocalCommandBus(new ICommandHandler[]
        {
            new PlayHandler(player), new PauseHandler(player), new SeekHandler(player), new LoadHandler(player),
            new LoopSetHandler(player), new LoopToggleHandler(player), new LoopClearHandler(player),
            new LoopBarsHandler(player), new LoopShiftHandler(player), new LoopScaleHandler(player),
            new CountInSetHandler(player), new PlaybackSpeedHandler(player), new TempoSetHandler(player),
            new TrainerSetHandler(player), new TrainerStopHandler(player),
        });
    }

    public Task<JsonElement> Run(string name, object? args = null) =>
        _bus.ExecuteAsync(name, JsonSerializer.SerializeToElement(args ?? new { }, CommandJson.Options), null, CancellationToken.None);

    /// <summary>Runs a command that must succeed and reads its result.</summary>
    public async Task<T> Ok<T>(string name, object? args = null)
    {
        var result = await Run(name, args);
        Assert.True(CommandJson.ErrorOf(result) is null, $"{name} failed: {CommandJson.ErrorOf(result)}");
        return result.Deserialize<T>(CommandJson.Options)!;
    }

    /// <summary>Runs a command that must fail and returns the sentence.</summary>
    public async Task<string> Fail(string name, object? args = null)
    {
        var result = await Run(name, args);
        return CommandJson.ErrorOf(result) ?? throw new Xunit.Sdk.XunitException($"{name} was expected to fail but returned {result}");
    }

    /// <summary>The loop a loop command returns.</summary>
    public async Task<PlayerLoop?> Loop(string name, object? args = null) => (await Ok<LoopResult>(name, args)).Loop;
}

/// <summary>Beat grids for the player tests: a steady one, and one that speeds up.</summary>
internal static class TestGrids
{
    /// <summary>Beats from <paramref name="phase"/> every <paramref name="period"/> samples up to <paramref name="length"/>, all at <paramref name="confidence"/>.</summary>
    public static BeatGrid Steady(double phase, double period, long length, int sampleRate = PlayerRig.SampleRate, double confidence = 1)
    {
        var beats = new List<double>();
        for (double b = phase; b < length; b += period) beats.Add(b);
        return new BeatGrid(60.0 * sampleRate / period, confidence, beats, beats.Select(_ => confidence).ToArray(), sampleRate);
    }

    /// <summary>Beats whose period shrinks steadily from <paramref name="firstPeriod"/> to <paramref name="lastPeriod"/> over 40 beats (a song that speeds up), up to <paramref name="length"/>.</summary>
    public static BeatGrid Ramp(double phase, double firstPeriod, double lastPeriod, long length, int sampleRate = PlayerRig.SampleRate)
    {
        var beats = new List<double>();
        double at = phase;
        for (int k = 0; at < length; k++)
        {
            beats.Add(at);
            at += firstPeriod + (lastPeriod - firstPeriod) * Math.Min(1.0, k / 40.0);
        }
        double mean = (beats[^1] - beats[0]) / (beats.Count - 1);
        return new BeatGrid(60.0 * sampleRate / mean, 1, beats, beats.Select(_ => 1.0).ToArray(), sampleRate);
    }
}
