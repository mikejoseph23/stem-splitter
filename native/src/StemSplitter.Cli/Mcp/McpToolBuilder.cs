using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Shapes;

namespace StemSplitter.Cli.Mcp;

/// <summary>An argument an MCP client sent is wrong. The message is the sentence the client sees.</summary>
internal sealed class McpArgumentException : Exception
{
    public McpArgumentException(string message) : base(message) { }
}

/// <summary>
/// Turns catalog commands into MCP tools: the name with dots replaced by underscores, the description from the command's
/// summary, and the input schema from the <see cref="CommandArgAttribute"/>s on its argument record (the same source the
/// CLI's verbs use). Nothing here names a command, so a command added to the catalog is a tool by itself.
/// </summary>
internal static class McpToolBuilder
{
    /// <summary><c>stem.mute</c> becomes <c>stem_mute</c>.</summary>
    public static string ToolName(string commandName) => commandName.Replace('.', '_');

    /// <summary>The catalog command a tool name stands for, or null.</summary>
    public static CommandSpec? Find(IEnumerable<CommandSpec> catalog, string toolName) =>
        catalog.FirstOrDefault(s => string.Equals(ToolName(s.Name), toolName, StringComparison.Ordinal));

    /// <summary>The tool for one command.</summary>
    public static Tool ToTool(CommandSpec spec)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var (property, attr) in Arguments(spec))
        {
            properties[JsonName(property)] = Schema(property, attr);
            if (attr.Required) required.Add((JsonNode?)JsonValue.Create(JsonName(property)));
        }

        var schema = new JsonObject { ["type"] = "object", ["properties"] = properties };
        if (required.Count > 0) schema["required"] = required;
        return new Tool
        {
            Name = ToolName(spec.Name),
            Description = spec.Scope == CommandScope.Remote
                ? $"{spec.Summary} Needs the Stem Splitter app (or `stem-splitter host`) to be running."
                : spec.Summary,
            InputSchema = JsonSerializer.SerializeToElement(schema),
            Annotations = new ToolAnnotations { Title = spec.Name },
        };
    }

    /// <summary>
    /// The JSON arguments the command takes, from what the client sent: unknown names and wrong types are refused with a
    /// sentence, a path is made absolute against <paramref name="currentDirectory"/> (as the CLI does) and an argument
    /// the client left out gets its catalog default.
    /// </summary>
    /// <exception cref="McpArgumentException">An argument is missing, unknown or of the wrong kind.</exception>
    public static JsonElement BindArguments(CommandSpec spec, IDictionary<string, JsonElement>? given, string currentDirectory)
    {
        var fields = Arguments(spec).ToDictionary(x => JsonName(x.Property), StringComparer.Ordinal);
        given ??= new Dictionary<string, JsonElement>();

        foreach (string name in given.Keys)
            if (IsPersonOnly(spec, name))
                throw new McpArgumentException($"\"{name}\" of {ToolName(spec.Name)} is for the person to give, in the app or in a terminal.");
            else if (!fields.ContainsKey(name))
                throw new McpArgumentException($"{ToolName(spec.Name)} has no argument named \"{name}\"." + (fields.Count == 0 ? " It takes no arguments." : $" It takes: {string.Join(", ", fields.Keys)}."));

        var bound = new JsonObject();
        foreach (var (name, (property, attr)) in fields)
        {
            if (!given.TryGetValue(name, out var value) || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                if (attr.Required) throw new McpArgumentException($"{ToolName(spec.Name)} needs \"{name}\": {attr.Help}");
                if (attr.Default is not null)
                    bound[name] = JsonValue.Create(attr.IsPath ? Path.GetFullPath(attr.Default, currentDirectory) : attr.Default);
                continue;
            }
            bound[name] = Convert(spec, name, property, attr, value, currentDirectory);
        }
        return JsonSerializer.SerializeToElement(bound);
    }

    private static JsonNode? Convert(CommandSpec spec, string name, PropertyInfo property, CommandArgAttribute attr, JsonElement value, string cwd)
    {
        var type = Underlying(property);
        string where = $"\"{name}\" of {ToolName(spec.Name)}";
        if (type == typeof(bool))
        {
            if (value.ValueKind is JsonValueKind.True or JsonValueKind.False) return JsonValue.Create(value.GetBoolean());
            if (value.ValueKind == JsonValueKind.String)
                switch (value.GetString()!.ToLowerInvariant())
                {
                    case "on" or "true" or "yes": return JsonValue.Create(true);
                    case "off" or "false" or "no": return JsonValue.Create(false);
                }
            throw new McpArgumentException($"{where} must be true or false.");
        }
        if (type == typeof(int))
        {
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int i)) return JsonValue.Create(i);
            throw new McpArgumentException($"{where} must be a whole number.");
        }
        if (type == typeof(double))
        {
            if (value.ValueKind == JsonValueKind.Number) return JsonValue.Create(value.GetDouble());
            throw new McpArgumentException($"{where} must be a number.");
        }
        if (type == typeof(string[]))
        {
            if (value.ValueKind == JsonValueKind.String) return new JsonArray(JsonValue.Create(value.GetString()));
            if (value.ValueKind == JsonValueKind.Array && value.EnumerateArray().All(e => e.ValueKind == JsonValueKind.String))
                return new JsonArray(value.EnumerateArray().Select(e => (JsonNode?)JsonValue.Create(e.GetString())).ToArray());
            throw new McpArgumentException($"{where} must be a list of strings.");
        }
        if (value.ValueKind != JsonValueKind.String) throw new McpArgumentException($"{where} must be a string.");
        string text = value.GetString()!;
        if (attr.Choices is { Length: > 0 } choices && !choices.Contains(text, StringComparer.Ordinal))
            throw new McpArgumentException($"{where} must be one of: {string.Join(", ", choices)}.");
        return JsonValue.Create(attr.IsPath ? Path.GetFullPath(text, cwd) : text);
    }

    private static JsonObject Schema(PropertyInfo property, CommandArgAttribute attr)
    {
        var type = Underlying(property);
        var schema = new JsonObject();
        if (type == typeof(bool)) schema["type"] = "boolean";
        else if (type == typeof(int)) schema["type"] = "integer";
        else if (type == typeof(double)) schema["type"] = "number";
        else if (type == typeof(string[]))
        {
            schema["type"] = "array";
            schema["items"] = new JsonObject { ["type"] = "string" };
        }
        else
        {
            schema["type"] = "string";
            if (attr.Choices is { Length: > 0 } choices)
                schema["enum"] = new JsonArray(choices.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray());
        }
        string help = attr.Help;
        if (attr.IsPath) help += " A relative path is relative to where the server was started.";
        schema["description"] = attr.Default is null ? help : $"{help} (default: {attr.Default})";
        return schema;
    }

    private static IEnumerable<(PropertyInfo Property, CommandArgAttribute Attr)> Arguments(CommandSpec spec) =>
        spec.Args.GetProperties()
            .Select(p => (Property: p, Attr: p.GetCustomAttribute<CommandArgAttribute>()))
            .Where(x => x.Attr is { PersonOnly: false })
            .Select(x => (x.Property, x.Attr!))
            .OrderBy(x => x.Item2.Position < 0 ? int.MaxValue : x.Item2.Position);

    private static bool IsPersonOnly(CommandSpec spec, string name) =>
        spec.Args.GetProperties().Any(p => JsonName(p) == name && p.GetCustomAttribute<CommandArgAttribute>() is { PersonOnly: true });

    private static string JsonName(PropertyInfo property) => JsonNamingPolicy.CamelCase.ConvertName(property.Name);

    private static Type Underlying(PropertyInfo property) => Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
}
