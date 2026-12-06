#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text.Json;
using StemSplitter.Cli;
using StemSplitter.Cli.Mcp;
using StemSplitter.Cli.Tests.Mcp;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Player;
using StemSplitter.Hosting;

namespace StemSplitter.Cli.Tests;

/// <summary>
/// The 2.1.0 loop and trainer commands on the command line and over MCP: the words parse into the catalog's arguments, the
/// <c>--json</c> output is the result record, and the tool list is the catalog's. The rules behind them are tested in the
/// core (<c>LoopCommandBusTests</c>, <c>TrainerCommandBusTests</c>).
/// </summary>
public class LoopTrainerVerbTests : IDisposable
{
    private static readonly string[] NewCommands =
    {
        CommandNames.LoopSet, CommandNames.LoopBars, CommandNames.LoopShift, CommandNames.LoopScale,
        CommandNames.TrainerSet, CommandNames.TrainerStop, CommandNames.TempoSet, CommandNames.TempoGrid,
    };

    private readonly CliTestRig _rig = new();

    public void Dispose() => _rig.Dispose();

    private static string Compact(JsonElement element) => JsonSerializer.Serialize(element);

    [Fact]
    public void The_verbs_parse_into_the_arguments_the_catalog_names()
    {
        Assert.Equal("""{"count":4}""", Compact(_rig.Bind("loop", "bars", "4").Args));
        Assert.Equal("""{"count":2,"from":12.5}""", Compact(_rig.Bind("loop", "bars", "2", "--from", "12.5").Args));
        Assert.Equal("""{"direction":"back"}""", Compact(_rig.Bind("loop", "shift", "back").Args));
        Assert.Equal("""{"change":"double"}""", Compact(_rig.Bind("loop", "scale", "double").Args));
        Assert.Equal("""{"start":1.5,"end":3,"snap":"bar"}""", Compact(_rig.Bind("loop", "set", "1.5", "3", "--snap", "bar").Args));
        Assert.Equal("""{"start":1.5,"snap":"off"}""", Compact(_rig.Bind("loop", "set", "1.5", "--snap", "off").Args));

        Assert.Equal("""{"start":70,"step":5,"every":2}""", Compact(_rig.Bind("trainer", "set", "--start", "70", "--step", "5", "--every", "2").Args));
        Assert.Equal("""{"start":60,"step":10,"every":3,"target":110,"on":true}""",
            Compact(_rig.Bind("trainer", "set", "--start", "60", "--step", "10", "--every", "3", "--target", "110", "--on", "true").Args));
        Assert.Equal("""{"on":false}""", Compact(_rig.Bind("trainer", "set", "--on", "false").Args));
        Assert.Equal("{}", Compact(_rig.Bind("trainer", "set").Args));
        Assert.Equal("{}", Compact(_rig.Bind("trainer", "stop").Args));
    }

    [Fact]
    public void Every_new_command_is_in_the_catalog_with_a_verb_and_a_tool_of_the_same_arguments()
    {
        CliApp.Describe(_rig.Options(TextWriter.Null, TextWriter.Null), out var verbs);
        foreach (string name in NewCommands)
        {
            var spec = CommandCatalog.Get(name);
            var verb = verbs.Single(v => v.Spec.Name == name);
            Assert.Equal(spec.Summary, verb.Command.Description);
            Assert.Contains(verb.Command.Options, o => o.Name == "--json");

            var tool = McpToolBuilder.ToTool(spec);
            Assert.Equal(name.Replace('.', '_'), tool.Name);
            var properties = tool.InputSchema.TryGetProperty("properties", out var p) ? p.EnumerateObject().Select(x => x.Name).Order().ToArray() : [];
            var arguments = spec.Args.GetProperties().Where(x => x.GetCustomAttributes(typeof(CommandArgAttribute), false).Length > 0)
                .Select(x => JsonNamingPolicy.CamelCase.ConvertName(x.Name)).Order().ToArray();
            Assert.Equal(arguments, properties);
        }
        // The choices are in the tool's schema, so a client is told the words.
        var shift = McpToolBuilder.ToTool(CommandCatalog.Get(CommandNames.LoopShift));
        Assert.Equal(new[] { "back", "forward" }, shift.InputSchema.GetProperty("properties").GetProperty("direction").GetProperty("enum").EnumerateArray().Select(e => e.GetString()!));
        var snap = McpToolBuilder.ToTool(CommandCatalog.Get(CommandNames.LoopSet));
        Assert.Equal(new[] { "beat", "bar", "off" }, snap.InputSchema.GetProperty("properties").GetProperty("snap").GetProperty("enum").EnumerateArray().Select(e => e.GetString()!));
    }

    [Theory]
    [InlineData("loop", "shift", "sideways")]
    [InlineData("loop", "scale", "triple")]
    [InlineData("loop", "set", "1", "2", "--snap", "sixteenth")]
    [InlineData("loop", "bars")]
    [InlineData("trainer", "set", "--step", "five")]
    public async Task A_word_the_catalog_does_not_list_is_a_usage_error_before_any_host_is_asked(params string[] line)
    {
        var (exit, output, error) = await _rig.Run(line);
        Assert.NotEqual(0, exit);
        Assert.NotEmpty(error); // the parser's complaint (the usage goes to stdout)
        Assert.DoesNotContain(CommandCatalog.NoHostSentence, error); // it never got as far as looking for a host
    }

    [Fact]
    public async Task With_no_host_running_the_new_commands_say_so_like_the_others()
    {
        foreach (string[] line in new[] { new[] { "loop", "bars", "4" }, new[] { "loop", "shift", "back" }, new[] { "trainer", "set" }, new[] { "trainer", "stop" } })
        {
            var (exit, output, error) = await _rig.Run(line);
            Assert.Equal(CliApp.Failed, exit);
            Assert.Empty(output);
            Assert.Equal("Error: " + CommandCatalog.NoHostSentence, error.Trim());
        }
    }

    [Fact]
    public async Task Json_output_of_the_loop_and_trainer_verbs_is_the_result_record_the_player_state_agrees_with()
    {
        string id = _rig.MakeTrack("practice", samples: 441_000);
        await using var app = AppHost.Create(_rig.Host);
        await app.StartAsync();
        await app.Control.StartAsync(); // the socket the command line finds
        var player = app.Host.Get<StemPlayer>();
        var (exit, _, error) = await _rig.Run("load", "--id", id);
        Assert.True(exit == 0, error);

        async Task<JsonElement> Json(params string[] line)
        {
            var (code, output, err) = await _rig.Run(line.Append("--json").ToArray());
            Assert.True(code == 0, $"{string.Join(' ', line)}: {err} {output}");
            return JsonDocument.Parse(output).RootElement.Clone();
        }

        // loop set: the loop as set, in the record's own names.
        var json = await Json("loop", "set", "1", "3", "--snap", "off");
        Assert.Equal(1.0, json.GetProperty("loop").GetProperty("start").GetDouble());
        Assert.Equal(3.0, json.GetProperty("loop").GetProperty("end").GetDouble());
        Assert.True(json.GetProperty("loop").GetProperty("on").GetBoolean());
        Assert.Equal(player.Current.Loop, json.Deserialize<LoopResult>(CommandJson.Options)!.Loop);

        // shift and scale, by seconds with no grid under the loop.
        json = await Json("loop", "shift", "forward");
        Assert.Equal(new PlayerLoop(3, 5, true), json.Deserialize<LoopResult>(CommandJson.Options)!.Loop);
        json = await Json("loop", "scale", "half");
        Assert.Equal(new PlayerLoop(3, 4, true), json.Deserialize<LoopResult>(CommandJson.Options)!.Loop);
        Assert.Equal(player.Current.Loop, json.Deserialize<LoopResult>(CommandJson.Options)!.Loop);

        // loop bars: no steady beat in this track, so a sentence and an error exit; --json carries it as { "error": ... }.
        var (code, output, err) = await _rig.Run("loop", "bars", "4", "--json");
        Assert.Equal(CliApp.Failed, code);
        Assert.Contains("Tap the tempo", JsonDocument.Parse(output).RootElement.GetProperty("error").GetString());
        Assert.Empty(err);

        // trainer set: the block, equal to what the player says now; stop turns it off and keeps the speed.
        json = await Json("trainer", "set", "--start", "70", "--step", "5", "--every", "2");
        var trainer = json.Deserialize<TrainerResult>(CommandJson.Options)!.Trainer!;
        Assert.Equal(new PlayerTrainer(true, 70, 5, 2, 100, 1, 12, false), trainer);
        Assert.Equal(trainer, player.Current.Trainer);
        Assert.Equal(0.7, player.Current.Speed);
        json = await Json("trainer", "stop");
        trainer = json.Deserialize<TrainerResult>(CommandJson.Options)!.Trainer!;
        Assert.False(trainer.On);
        Assert.Equal(player.Current.Trainer, trainer);
        Assert.Equal(0.7, player.Current.Speed);

        // The plain output of a refused command is the sentence on stderr.
        (code, output, err) = await _rig.Run("trainer", "set", "--start", "72");
        Assert.Equal(CliApp.Failed, code);
        Assert.Empty(output);
        Assert.StartsWith("Error: The trainer's start and target speeds must be", err);
    }

    [Fact]
    public async Task The_MCP_tool_list_has_the_new_tools_and_calling_them_returns_the_same_records()
    {
        string id = _rig.MakeTrack("practice", samples: 441_000);
        await using var app = AppHost.Create(_rig.Host);
        await app.StartAsync();
        await using var mcp = await McpRig.StartAsync(app.Commands, _rig.Temp);
        var tools = (await mcp.Client.ListToolsAsync()).Select(t => t.Name).Order().ToArray();
        Assert.Equal(CommandCatalog.All.Select(s => s.Name.Replace('.', '_')).Order(), tools);
        foreach (string name in NewCommands) Assert.Contains(name.Replace('.', '_'), tools);

        var (isError, text) = await mcp.CallAsync("load", new() { ["id"] = id });
        Assert.False(isError, text);
        (isError, text) = await mcp.CallAsync("loop_set", new() { ["start"] = 1.0, ["end"] = 3.0, ["snap"] = "off" });
        Assert.False(isError, text);
        Assert.Equal(new PlayerLoop(1, 3, true), McpRig.Json(text).RootElement.Deserialize<LoopResult>(CommandJson.Options)!.Loop);

        (isError, text) = await mcp.CallAsync("loop_scale", new() { ["change"] = "double" });
        Assert.False(isError, text);
        Assert.Equal(new PlayerLoop(1, 5, true), McpRig.Json(text).RootElement.Deserialize<LoopResult>(CommandJson.Options)!.Loop);

        (isError, text) = await mcp.CallAsync("trainer_set", new() { ["start"] = 80, ["every"] = 1 });
        Assert.False(isError, text);
        Assert.Equal(new PlayerTrainer(true, 80, 5, 1, 100, 1, 4, false), McpRig.Json(text).RootElement.Deserialize<TrainerResult>(CommandJson.Options)!.Trainer);

        (isError, text) = await mcp.CallAsync("trainer_stop");
        Assert.False(isError, text);
        Assert.False(McpRig.Json(text).RootElement.Deserialize<TrainerResult>(CommandJson.Options)!.Trainer!.On);

        (isError, text) = await mcp.CallAsync("loop_bars", new() { ["count"] = 4 });
        Assert.True(isError);
        Assert.Contains("Tap the tempo", text);
        (isError, text) = await mcp.CallAsync("trainer_set", new() { ["start"] = 72 });
        Assert.True(isError);
        Assert.StartsWith("The trainer's start and target speeds must be", text);
    }
}
