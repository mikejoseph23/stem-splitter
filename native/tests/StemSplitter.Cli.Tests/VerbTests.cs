#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.CommandLine;
using System.Text.Json;
using StemSplitter.Cli;
using StemSplitter.Core.Commands;

namespace StemSplitter.Cli.Tests;

public class VerbTests : IDisposable
{
    private readonly CliTestRig _rig = new();

    public void Dispose() => _rig.Dispose();

    private static IEnumerable<Command> Leaves(Command command) =>
        command.Subcommands.Count == 0 ? new[] { command } : command.Subcommands.SelectMany(Leaves);

    private static string PathOf(RootCommand root, Command leaf)
    {
        var words = new List<string>();
        bool Find(Command at)
        {
            if (at == leaf) return true;
            foreach (var child in at.Subcommands)
            {
                if (Find(child))
                {
                    words.Insert(0, child.Name);
                    return true;
                }
            }
            return false;
        }
        Find(root);
        return string.Join('.', words);
    }

    [Fact]
    public void Every_catalog_command_has_a_CLI_verb_and_every_verb_has_a_catalog_command()
    {
        var root = CliApp.Describe(_rig.Options(TextWriter.Null, TextWriter.Null), out var verbs);

        // Catalog -> verb: spelled with a space where the name has a dot.
        Assert.Equal(CommandCatalog.All.Select(s => s.Name).Order(), verbs.Select(v => v.Spec.Name).Order());
        foreach (var spec in CommandCatalog.All)
            Assert.Contains(spec.Name.Replace('.', ' '), verbs.Select(v => string.Join(' ', v.Path)));

        // Verb -> catalog: every leaf of the real command tree is a generated verb, except the CLI-only verbs, `host` and `mcp`.
        var leafNames = Leaves(root).Select(l => PathOf(root, l)).Order().ToList();
        Assert.Equal(CommandCatalog.All.Select(s => s.Name).Append("host").Append("mcp").Order(), leafNames);
    }

    [Fact]
    public void Every_verb_takes_json_and_has_help_text()
    {
        CliApp.Describe(_rig.Options(TextWriter.Null, TextWriter.Null), out var verbs);
        foreach (var verb in verbs)
        {
            Assert.Contains(verb.Command.Options, o => o.Name == "--json");
            Assert.Equal(verb.Spec.Summary, verb.Command.Description);
        }
    }

    [Fact]
    public void Split_takes_the_same_options_as_stem_split()
    {
        var (verb, args) = _rig.Bind("split", "song.mp3", "-o", "stems", "-m", "htdemucs", "--mp3");
        Assert.Equal("split", verb.Spec.Name);
        Assert.Equal(Path.Combine(_rig.Temp, "song.mp3"), args.GetProperty("input").GetString()); // relative to where it was typed
        Assert.Equal(Path.Combine(_rig.Temp, "stems"), args.GetProperty("outputDir").GetString());
        Assert.Equal("htdemucs", args.GetProperty("model").GetString());
        Assert.True(args.GetProperty("mp3").GetBoolean());
    }

    [Fact]
    public void Defaults_are_sent_as_absolute_paths_and_flags_left_out_are_left_out()
    {
        string song = Path.Combine(Path.GetPathRoot(_rig.Temp)!, "music", "song.mp3"); // absolute on every OS ("/music/..." has no drive on Windows)
        var (_, args) = _rig.Bind("split", song);
        Assert.Equal(song, args.GetProperty("input").GetString());
        Assert.Equal(Path.Combine(_rig.Temp, "output"), args.GetProperty("outputDir").GetString()); // a host elsewhere must not guess
        Assert.False(args.TryGetProperty("mp3", out _));
        Assert.False(args.TryGetProperty("model", out _));
    }

    [Fact]
    public void Switches_numbers_and_names_bind_to_the_arguments_the_commands_take()
    {
        Assert.Equal("""{"stem":"bass","on":true}""", Compact(_rig.Bind("stem", "mute", "bass", "on").Args));
        Assert.Equal("""{"stem":"drums","on":false}""", Compact(_rig.Bind("stem", "solo", "drums", "off").Args));
        Assert.Equal("""{"stem":"bass","db":-3.5}""", Compact(_rig.Bind("stem", "gain", "bass", "--", "-3.5").Args));
        Assert.Equal("""{"seconds":12.5}""", Compact(_rig.Bind("seek", "12.5").Args));
        Assert.Equal("""{"db":6}""", Compact(_rig.Bind("master", "gain", "6").Args));
        Assert.Equal("""{"kind":"input"}""", Compact(_rig.Bind("devices", "list", "--kind", "input").Args));
        Assert.Equal("""{"kind":"output"}""", Compact(_rig.Bind("devices", "list").Args));
        Assert.Equal("""{"id":"abc","peaks":true}""", Compact(_rig.Bind("library", "info", "abc", "--peaks").Args));
        Assert.Equal("""{"id":"x"}""", Compact(_rig.Bind("load", "--id", "x").Args));
        Assert.Equal("""{"kind":"systemAudio"}""", Compact(_rig.Bind("permissions", "request", "systemAudio").Args));
        Assert.Equal("""{"seconds":20,"runs":2}""", Compact(_rig.Bind("bench", "--seconds", "20", "--runs", "2").Args));
        Assert.Equal("{}", Compact(_rig.Bind("status").Args));
    }

    [Fact]
    public void Sharing_is_turned_on_in_a_terminal_but_an_MCP_client_can_only_look()
    {
        Assert.Equal("""{"accept":true}""", Compact(_rig.Bind("library", "share", "--accept").Args));
        var spec = CommandCatalog.Find("library.share")!;
        var properties = StemSplitter.Cli.Mcp.McpToolBuilder.ToTool(spec).InputSchema.GetProperty("properties").EnumerateObject().Select(p => p.Name);
        Assert.Equal(["check"], properties);
        var refused = Assert.Throws<StemSplitter.Cli.Mcp.McpArgumentException>(() => StemSplitter.Cli.Mcp.McpToolBuilder.BindArguments(spec,
            new Dictionary<string, JsonElement> { ["accept"] = JsonSerializer.SerializeToElement(true) }, _rig.Temp));
        Assert.Contains("for the person to give", refused.Message);
    }

    [Fact]
    public void Models_install_takes_an_explicit_accept_and_rebuild_and_defaults_to_the_default_model()
    {
        // D8: the same setup flow as the app's consent step; agreeing is a flag the user types, never a default.
        Assert.Equal("""{"id":"htdemucs"}""", Compact(_rig.Bind("models", "install").Args));
        Assert.Equal("""{"id":"htdemucs","accept":true}""", Compact(_rig.Bind("models", "install", "--accept").Args));
        Assert.Equal("""{"id":"htdemucs","accept":true,"rebuild":true}""", Compact(_rig.Bind("models", "install", "htdemucs", "--accept", "--rebuild").Args));

        // The MCP tool comes from the same catalog entry: same name (dot to underscore), same arguments, same default.
        CliApp.Describe(_rig.Options(TextWriter.Null, TextWriter.Null), out var verbs);
        var verb = verbs.Single(v => v.Spec.Name == CommandNames.ModelsInstall);
        var tool = StemSplitter.Cli.Mcp.McpToolBuilder.ToTool(verb.Spec);
        Assert.Equal("models_install", tool.Name);
        var properties = tool.InputSchema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order().ToList();
        Assert.Equal(new[] { "accept", "id", "rebuild" }, properties);
        Assert.Equal(new[] { "--accept", "--json", "--rebuild" }, verb.Command.Options.Select(o => o.Name).Order());
        Assert.False(tool.InputSchema.TryGetProperty("required", out _));
        var bound = StemSplitter.Cli.Mcp.McpToolBuilder.BindArguments(verb.Spec,
            new Dictionary<string, JsonElement> { ["accept"] = JsonSerializer.SerializeToElement(true) }, _rig.Temp);
        Assert.Equal(Compact(_rig.Bind("models", "install", "--accept").Args), Compact(bound));
    }

    [Fact]
    public void Repeated_options_become_lists_and_settings_take_only_the_ones_given()
    {
        var (_, export) = _rig.Bind("export", "abc", "--stem", "bass", "--stem", "drums");
        Assert.Equal(new[] { "bass", "drums" }, export.GetProperty("stem").EnumerateArray().Select(e => e.GetString()));
        Assert.False(export.TryGetProperty("mix", out _)); // separate files unless asked

        (_, export) = _rig.Bind("export", "abc", "--mix", "--except", "bass", "--except", "vocals");
        Assert.True(export.GetProperty("mix").GetBoolean());
        Assert.Equal(new[] { "bass", "vocals" }, export.GetProperty("except").EnumerateArray().Select(e => e.GetString()));

        Assert.Equal("""{"keepLiveStems":true}""", Compact(_rig.Bind("settings", "set", "--keep-live-stems").Args));
        Assert.Equal("""{"keepLiveStems":false,"inputDevice":"mic"}""", Compact(_rig.Bind("settings", "set", "--keep-live-stems", "false", "--input-device", "mic").Args));
    }

    [Fact]
    public async Task A_command_line_the_parser_rejects_exits_with_a_failure_and_says_why()
    {
        var (exit, _, err) = await _rig.Run("permissions", "request", "camera");
        Assert.NotEqual(0, exit);
        Assert.Contains("camera", err);

        (exit, _, err) = await _rig.Run("seek");
        Assert.NotEqual(0, exit);
        Assert.NotEmpty(err);

        (exit, _, err) = await _rig.Run("frobnicate");
        Assert.NotEqual(0, exit);
    }

    [Fact]
    public async Task A_switch_that_is_not_on_or_off_exits_with_the_usage_code()
    {
        var (exit, _, err) = await _rig.Run("stem", "mute", "bass", "maybe");
        Assert.Equal(CliApp.UsageError, exit);
        Assert.Contains("\"maybe\" is not on or off", err);
    }

    private static string Compact(JsonElement element) => JsonSerializer.Serialize(element);
}
