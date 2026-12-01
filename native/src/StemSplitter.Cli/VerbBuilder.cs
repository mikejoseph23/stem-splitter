using System.CommandLine;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Shapes;

namespace StemSplitter.Cli;

/// <summary>A verb the CLI generated for a catalog command, with the means to read its arguments off the command line.</summary>
internal sealed class Verb
{
    private readonly List<Field> _fields = new();

    public Verb(CommandSpec spec, Command command, Option<bool> json)
    {
        Spec = spec;
        Command = command;
        Json = json;
    }

    public CommandSpec Spec { get; }

    public Command Command { get; }

    public Option<bool> Json { get; }

    /// <summary>The words that select it: <c>["stem", "mute"]</c>.</summary>
    public IReadOnlyList<string> Path => Spec.Name.Split('.');

    public IReadOnlyList<Field> Fields => _fields;

    public void Add(Field field) => _fields.Add(field);

    /// <summary>Reads the parsed command line into the JSON arguments of the command.</summary>
    /// <exception cref="UsageException">A value the parser accepted as text is not one the command takes (on or off, say).</exception>
    public JsonElement Bind(ParseResult parsed, string currentDirectory)
    {
        var args = new JsonObject();
        foreach (var field in _fields)
        {
            var value = field.Read(parsed, currentDirectory);
            if (value is not null) args[field.JsonName] = value;
        }
        return JsonSerializer.SerializeToElement(args);
    }
}

/// <summary>A value on the command line is wrong in a way the parser cannot see. The message is the sentence to print.</summary>
internal sealed class UsageException : Exception
{
    public UsageException(string message) : base(message) { }
}

/// <summary>One argument property of a command, as a positional argument or an option.</summary>
internal sealed class Field
{
    private readonly PropertyInfo _property;
    private readonly CommandArgAttribute _attribute;
    private readonly Symbol _symbol;
    private readonly Type _type;

    public Field(PropertyInfo property, CommandArgAttribute attribute, Symbol symbol)
    {
        _property = property;
        _attribute = attribute;
        _symbol = symbol;
        _type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
    }

    public string JsonName => JsonNamingPolicy.CamelCase.ConvertName(_property.Name);

    public JsonNode? Read(ParseResult parsed, string currentDirectory)
    {
        bool present = IsPresent(parsed);
        if (!present)
        {
            if (_attribute.Default is null) return null;
            return JsonValue.Create(_attribute.IsPath ? Absolute(_attribute.Default, currentDirectory) : _attribute.Default);
        }

        if (_type == typeof(bool))
        {
            if (_symbol is Argument<string> text) return JsonValue.Create(ParseSwitch(parsed.GetValue(text)!, JsonName));
            return JsonValue.Create(parsed.GetValue((Option<bool>)_symbol));
        }
        if (_type == typeof(int)) return JsonValue.Create(_symbol is Argument<int> a ? parsed.GetValue(a) : parsed.GetValue((Option<int>)_symbol));
        if (_type == typeof(double)) return JsonValue.Create(_symbol is Argument<double> a ? parsed.GetValue(a) : parsed.GetValue((Option<double>)_symbol));
        if (_type == typeof(string[]))
        {
            var items = parsed.GetValue((Option<string[]>)_symbol) ?? [];
            return new JsonArray(items.Select(i => (JsonNode?)JsonValue.Create(i)).ToArray());
        }
        string value = (_symbol is Argument<string> s ? parsed.GetValue(s) : parsed.GetValue((Option<string>)_symbol)) ?? "";
        return JsonValue.Create(_attribute.IsPath ? Absolute(value, currentDirectory) : value);
    }

    private bool IsPresent(ParseResult parsed) => _symbol switch
    {
        Option option => parsed.GetResult(option) is { } result && !result.Implicit,
        Argument argument => parsed.GetResult(argument) is { } result && result.Tokens.Count > 0,
        _ => false,
    };

    private static string Absolute(string path, string currentDirectory) =>
        Path.GetFullPath(path, currentDirectory);

    private static bool ParseSwitch(string text, string name) => text.ToLowerInvariant() switch
    {
        "on" or "true" or "yes" or "1" => true,
        "off" or "false" or "no" or "0" => false,
        _ => throw new UsageException($"\"{text}\" is not on or off (for {name})."),
    };
}

/// <summary>
/// Turns the command catalog into System.CommandLine verbs: one per command, the dot in the name becoming a word break
/// (<c>stem.mute</c> is <c>stem mute</c>). Arguments come from the <see cref="CommandArgAttribute"/>s on the argument
/// record, so a command added to the catalog needs no CLI code.
/// </summary>
internal static class VerbBuilder
{
    public static IReadOnlyList<Verb> Build(RootCommand root, Func<Verb, ParseResult, CancellationToken, Task<int>> run)
    {
        var verbs = new List<Verb>();
        var groups = new Dictionary<string, Command>(StringComparer.Ordinal);
        foreach (var spec in CommandCatalog.All)
        {
            var words = spec.Name.Split('.');
            var command = new Command(words[^1], spec.Summary);
            var json = new Option<bool>("--json") { Description = "Print the result as JSON." };
            command.Add(json);
            var verb = new Verb(spec, command, json);
            AddFields(verb);
            command.SetAction((parsed, ct) => run(verb, parsed, ct));
            verbs.Add(verb);

            Command parent = root;
            for (int i = 0; i < words.Length - 1; i++)
            {
                string key = string.Join('.', words.Take(i + 1));
                if (!groups.TryGetValue(key, out var group))
                {
                    group = new Command(words[i], $"{Capitalize(words[i])} commands.");
                    parent.Add(group);
                    groups[key] = group;
                }
                parent = group;
            }
            parent.Add(command);
        }
        return verbs;
    }

    private static void AddFields(Verb verb)
    {
        var properties = verb.Spec.Args.GetProperties()
            .Select(p => (Property: p, Attr: p.GetCustomAttribute<CommandArgAttribute>()))
            .Where(x => x.Attr is not null)
            .ToList();

        foreach (var (property, attr) in properties.Where(x => x.Attr!.Position >= 0).OrderBy(x => x.Attr!.Position))
        {
            var symbol = NewArgument(property, attr!);
            verb.Command.Add((Argument)symbol);
            verb.Add(new Field(property, attr!, symbol));
        }
        foreach (var (property, attr) in properties.Where(x => x.Attr!.Position < 0))
        {
            var symbol = NewOption(property, attr!);
            verb.Command.Add((Option)symbol);
            verb.Add(new Field(property, attr!, symbol));
        }
    }

    private static Symbol NewArgument(PropertyInfo property, CommandArgAttribute attr)
    {
        var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        string name = Kebab(property.Name);
        string help = Describe(attr);
        var arity = attr.Required ? ArgumentArity.ExactlyOne : ArgumentArity.ZeroOrOne;
        if (type == typeof(double)) return new Argument<double>(name) { Description = help, Arity = arity };
        if (type == typeof(int)) return new Argument<int>(name) { Description = help, Arity = arity };
        // Strings, and the on/off arguments (parsed by Field so the sentence can name the argument).
        var argument = new Argument<string>(type == typeof(bool) ? "on|off" : name) { Description = help, Arity = arity };
        if (attr.Choices is { Length: > 0 }) argument.AcceptOnlyFromAmong(attr.Choices);
        return argument;
    }

    private static Symbol NewOption(PropertyInfo property, CommandArgAttribute attr)
    {
        var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        var names = new List<string> { "--" + Kebab(property.Name) };
        if (attr.Short is not null) names.Add("-" + attr.Short);
        string help = Describe(attr);
        Option option;
        if (type == typeof(bool)) option = new Option<bool>(names[0], names.Skip(1).ToArray()) { Description = help };
        else if (type == typeof(int)) option = new Option<int>(names[0], names.Skip(1).ToArray()) { Description = help };
        else if (type == typeof(double)) option = new Option<double>(names[0], names.Skip(1).ToArray()) { Description = help };
        else if (type == typeof(string[])) option = new Option<string[]>(names[0], names.Skip(1).ToArray()) { Description = help, AllowMultipleArgumentsPerToken = true };
        else
        {
            var text = new Option<string>(names[0], names.Skip(1).ToArray()) { Description = help };
            if (attr.Choices is { Length: > 0 }) text.AcceptOnlyFromAmong(attr.Choices);
            option = text;
        }
        option.Required = attr.Required;
        return option;
    }

    private static string Describe(CommandArgAttribute attr) =>
        attr.Default is null ? attr.Help : $"{attr.Help} (default: {attr.Default})";

    /// <summary><c>OutputDir</c> becomes <c>output-dir</c>.</summary>
    internal static string Kebab(string pascal)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < pascal.Length; i++)
        {
            char c = pascal[i];
            if (char.IsUpper(c) && i > 0) sb.Append('-');
            sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    private static string Capitalize(string word) => char.ToUpperInvariant(word[0]) + word[1..];
}
