#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text.Json;
using StemSplitter.Cli.Mcp;
using StemSplitter.Core.Commands;

namespace StemSplitter.Cli.Tests.Mcp;

/// <summary>An in-process MCP client against the server, over a host built with fakes on a temp folder.</summary>
public class McpServerTests : IAsyncLifetime
{
    private readonly CliTestRig _rig = new();
    private McpRig _mcp = null!;

    public async ValueTask InitializeAsync() => _mcp = await McpRig.OverHostAsync(_rig);

    public async ValueTask DisposeAsync()
    {
        await _mcp.DisposeAsync();
        _rig.Dispose();
    }

    [Fact]
    public async Task The_tool_list_equals_the_catalog_read_at_run_time()
    {
        var tools = await _mcp.Client.ListToolsAsync();

        // Whatever the catalog holds now: this keeps passing as later milestones add commands.
        Assert.Equal(CommandCatalog.All.Select(s => s.Name.Replace('.', '_')).Order(), tools.Select(t => t.Name).Order());
        Assert.DoesNotContain(tools, t => t.Name.Contains('.'));
        foreach (var spec in CommandCatalog.All)
        {
            var tool = tools.Single(t => t.Name == spec.Name.Replace('.', '_'));
            Assert.StartsWith(spec.Summary, tool.Description);
            Assert.Equal("object", tool.JsonSchema.GetProperty("type").GetString());
        }
    }

    [Fact]
    public async Task Each_input_schema_comes_from_the_argument_attributes()
    {
        var tools = (await _mcp.Client.ListToolsAsync()).ToDictionary(t => t.Name);

        var info = tools["library_info"].JsonSchema;
        Assert.Equal("string", info.GetProperty("properties").GetProperty("id").GetProperty("type").GetString());
        Assert.Equal("boolean", info.GetProperty("properties").GetProperty("peaks").GetProperty("type").GetString());
        Assert.Equal(["id"], info.GetProperty("required").EnumerateArray().Select(e => e.GetString()!).ToArray());

        var split = tools["split"].JsonSchema.GetProperty("properties");
        Assert.Equal(["input", "outputDir", "model", "mp3"], split.EnumerateObject().Select(p => p.Name).ToArray());

        var devices = tools["devices_list"].JsonSchema.GetProperty("properties").GetProperty("kind");
        Assert.Equal(["output", "input"], devices.GetProperty("enum").EnumerateArray().Select(e => e.GetString()!).ToArray());

        Assert.Equal("number", tools["stem_gain"].JsonSchema.GetProperty("properties").GetProperty("db").GetProperty("type").GetString());
        Assert.False(tools["status"].JsonSchema.TryGetProperty("required", out _));
        Assert.Contains("stem-splitter host", tools["status"].Description); // a remote tool says what it needs
        Assert.DoesNotContain("stem-splitter host", tools["library_list"].Description);
    }

    [Fact]
    public async Task Library_list_round_trips_the_JSON_the_CLI_prints()
    {
        var empty = await _mcp.CallAsync("library_list");
        Assert.False(empty.IsError);
        using (var json = McpRig.Json(empty.Text))
            Assert.Empty(json.RootElement.GetProperty("tracks").EnumerateArray());

        string id = _rig.MakeTrack("my song");
        var result = await _mcp.CallAsync("library_list");
        Assert.False(result.IsError);
        using var parsed = McpRig.Json(result.Text);
        var track = parsed.RootElement.GetProperty("tracks")[0];
        Assert.Equal(id, track.GetProperty("id").GetString());
        Assert.Equal("my song", track.GetProperty("title").GetString());

        var info = await _mcp.CallAsync("library_info", new() { ["id"] = id });
        Assert.False(info.IsError);
        using var infoJson = McpRig.Json(info.Text);
        Assert.Equal(id, infoJson.RootElement.GetProperty("track").GetProperty("id").GetString());
    }

    [Fact]
    public async Task Status_with_no_host_is_an_error_that_says_what_to_do()
    {
        var (isError, text) = await _mcp.CallAsync("status");
        Assert.True(isError);
        Assert.Equal(CommandCatalog.NoHostSentence, text);
        Assert.Contains("stem-splitter host", text);

        // Every remote tool answers the same way, with arguments or without.
        var mute = await _mcp.CallAsync("stem_mute", new() { ["stem"] = "bass", ["on"] = true });
        Assert.True(mute.IsError);
        Assert.Equal(CommandCatalog.NoHostSentence, mute.Text);
    }

    [Fact]
    public async Task A_failed_command_is_a_readable_error_result_not_a_protocol_failure()
    {
        var (isError, text) = await _mcp.CallAsync("library_info", new() { ["id"] = "nope" });
        Assert.True(isError);
        Assert.Contains("There is no track \"nope\"", text);

        // The connection is still good afterwards.
        Assert.False((await _mcp.CallAsync("library_list")).IsError);
    }

    [Fact]
    public async Task Wrong_arguments_are_refused_with_a_sentence_that_names_the_argument()
    {
        var missing = await _mcp.CallAsync("library_info");
        Assert.True(missing.IsError);
        Assert.Contains("needs \"id\"", missing.Text);

        var unknown = await _mcp.CallAsync("library_info", new() { ["id"] = "x", ["colour"] = "red" });
        Assert.True(unknown.IsError);
        Assert.Contains("no argument named \"colour\"", unknown.Text);

        var wrongType = await _mcp.CallAsync("seek", new() { ["seconds"] = "soon" });
        Assert.True(wrongType.IsError);
        Assert.Contains("must be a number", wrongType.Text);

        var badChoice = await _mcp.CallAsync("devices_list", new() { ["kind"] = "midi" });
        Assert.True(badChoice.IsError);
        Assert.Contains("output, input", badChoice.Text);

        var noSuchTool = await _mcp.CallAsync("library.list"); // the dotted name is the CLI's spelling, not the tool's
        Assert.True(noSuchTool.IsError);
        Assert.Contains("no tool named", noSuchTool.Text);
    }

    [Fact]
    public void Arguments_get_the_defaults_and_absolute_paths_the_CLI_gives()
    {
        var split = CommandCatalog.Get("split");
        var bound = McpToolBuilder.BindArguments(split, new Dictionary<string, JsonElement> { ["input"] = JsonSerializer.SerializeToElement("a/song.mp3") }, _rig.Temp);
        Assert.Equal(Path.Combine(_rig.Temp, "a", "song.mp3"), bound.GetProperty("input").GetString());
        Assert.Equal(Path.Combine(_rig.Temp, "output"), bound.GetProperty("outputDir").GetString());
        Assert.False(bound.TryGetProperty("mp3", out _));

        var devices = McpToolBuilder.BindArguments(CommandCatalog.Get("devices.list"), null, _rig.Temp);
        Assert.Equal("output", devices.GetProperty("kind").GetString());

        // A list argument takes one string too, and an on/off switch takes the words.
        var export = McpToolBuilder.BindArguments(CommandCatalog.Get("export"), new Dictionary<string, JsonElement>
        {
            ["id"] = JsonSerializer.SerializeToElement("t"),
            ["stem"] = JsonSerializer.SerializeToElement("drums"),
            ["mp3"] = JsonSerializer.SerializeToElement("on"),
            ["except"] = JsonSerializer.SerializeToElement("vocals"),
            ["mix"] = JsonSerializer.SerializeToElement(true),
        }, _rig.Temp);
        Assert.Equal(["drums"], export.GetProperty("stem").EnumerateArray().Select(e => e.GetString()!).ToArray());
        Assert.True(export.GetProperty("mp3").GetBoolean());
        Assert.Equal(["vocals"], export.GetProperty("except").EnumerateArray().Select(e => e.GetString()!).ToArray());
        Assert.True(export.GetProperty("mix").GetBoolean());
    }
}
