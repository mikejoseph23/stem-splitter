using StemSplitter.Core.Commands.Shapes;
using System.Text.Json;
using System.Text.Json.Serialization;
using StemSplitter.Core.Localization;

namespace StemSplitter.Core.Commands;

/// <summary>The JSON options every command argument and result uses: camelCase, enums as camelCase strings, nulls left out.</summary>
public static class CommandJson
{
    /// <summary>Same as the view models' <c>BusClient.Json</c>.</summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Serializes a value to a JSON element.</summary>
    public static JsonElement ToElement(object? value, Type? type = null) =>
        JsonSerializer.SerializeToElement(value, type ?? value?.GetType() ?? typeof(object), Options);

    /// <summary>The result of a command that failed: <c>{ "error": "…" }</c>.</summary>
    public static JsonElement Error(string message) =>
        JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["error"] = message }, Options);

    /// <summary>
    /// The result of a command that failed for a known reason: <c>{ "error": { "message": "…", "code": "…", "detail": "…" } }</c>.
    /// <paramref name="code"/> names the reason for a UI to act on (<c>models.install</c>: <see cref="Models.ModelSetupNotice.ErrorCode"/>);
    /// <paramref name="detail"/> is the technical sentence behind the plain one, or null. Still an error result:
    /// <c>error</c> is the only member.
    /// </summary>
    public static JsonElement Error(string message, string? code, string? detail = null)
    {
        if (code is null && detail is null) return Error(message);
        var error = new Dictionary<string, string> { ["message"] = message };
        if (code is not null) error["code"] = code;
        if (detail is not null) error["detail"] = detail;
        return JsonSerializer.SerializeToElement(new Dictionary<string, object> { ["error"] = error }, Options);
    }

    /// <summary>The <c>code</c> of an error result written by <see cref="Error(string, string?, string?)"/>, or null.</summary>
    public static string? ErrorCodeOf(JsonElement result) => ErrorMember(result, "code");

    /// <summary>The <c>detail</c> of an error result written by <see cref="Error(string, string?, string?)"/>, or null.</summary>
    public static string? ErrorDetailOf(JsonElement result) => ErrorMember(result, "detail");

    private static string? ErrorMember(JsonElement result, string name)
    {
        if (ErrorOf(result) is null) return null;
        var error = result.GetProperty("error");
        return error.ValueKind == JsonValueKind.Object && error.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    /// <summary>
    /// The sentence in an error result, or null when the result is not an error. An error result is an object with
    /// <c>error</c> as its only member: the player snapshot that <c>status</c> returns has an <c>error</c> member of its
    /// own (why the player stopped), and that is a state, not a failed command.
    /// </summary>
    public static string? ErrorOf(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("error", out var error)) return null;
        if (result.EnumerateObject().Skip(1).Any()) return null;
        return error.ValueKind switch
        {
            JsonValueKind.String => error.GetString(),
            JsonValueKind.Object when error.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String => m.GetString(),
            JsonValueKind.Null => null,
            _ => error.ToString(),
        };
    }
}

/// <summary>A command could not be carried out, for a reason the user can act on. The message is the sentence shown.</summary>
public sealed class CommandException : Exception
{
    /// <summary>Builds the exception with the sentence to show.</summary>
    public CommandException(string message, Exception? inner = null) : base(message, inner) { }

    /// <summary>Names the reason, so a UI can act on it (the error result's <c>code</c>); null for most failures.</summary>
    public string? Code { get; init; }

    /// <summary>The technical sentence behind the plain one (the error result's <c>detail</c>), or null.</summary>
    public string? Detail { get; init; }
}

/// <summary>What a handler gets besides its arguments.</summary>
/// <param name="Progress">Where to report progress of a long command, or null when nobody listens.</param>
/// <param name="Ct">Cancelled when the caller gives up (a client that disconnected, Ctrl-C).</param>
public readonly record struct CommandContext(IProgress<CommandProgress>? Progress, CancellationToken Ct)
{
    /// <summary>Reports progress if anyone is listening.</summary>
    public void Report(string message, double? fraction = null) => Progress?.Report(new CommandProgress(message, fraction));

    /// <summary>Reports progress on a named step (<see cref="CommandProgress.Stage"/>) if anyone is listening.</summary>
    public void Report(string message, double? fraction, string? stage) => Progress?.Report(new CommandProgress(message, fraction, stage));
}

/// <summary>Runs one command. Handlers let exceptions bubble; <see cref="LocalCommandBus"/> turns them into error results.</summary>
public interface ICommandHandler
{
    /// <summary>The catalog entry this handler serves.</summary>
    CommandSpec Spec { get; }

    /// <summary>Runs the command and returns a value of <see cref="CommandSpec.Result"/>.</summary>
    Task<object> HandleAsync(JsonElement args, CommandContext context);
}

/// <summary>Base for a handler: binds the JSON arguments to <typeparamref name="TArgs"/> and hands the result back untyped.</summary>
public abstract class CommandHandler<TArgs, TResult> : ICommandHandler
    where TArgs : class, new()
    where TResult : class
{
    /// <summary>Builds a handler for the catalog entry named <paramref name="name"/>.</summary>
    protected CommandHandler(string name)
    {
        Spec = CommandCatalog.Get(name);
        if (Spec.Args != typeof(TArgs) || Spec.Result != typeof(TResult))
            throw new InvalidOperationException($"{name} is declared with {Spec.Args.Name} and {Spec.Result.Name} in the catalog.");
    }

    /// <inheritdoc />
    public CommandSpec Spec { get; }

    /// <inheritdoc />
    public async Task<object> HandleAsync(JsonElement args, CommandContext context)
    {
        TArgs bound;
        if (args.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) bound = new TArgs();
        else
        {
            try { bound = args.Deserialize<TArgs>(CommandJson.Options) ?? new TArgs(); }
            catch (JsonException ex)
            {
                throw new CommandException(CoreText.Format("Command.InvalidArguments", Spec.Name, ex.Message), ex);
            }
        }
        return await RunAsync(bound, context).ConfigureAwait(false);
    }

    /// <summary>Does the work.</summary>
    protected abstract Task<TResult> RunAsync(TArgs args, CommandContext context);

    /// <summary>The argument's value, or a sentence saying it is missing.</summary>
    protected static string Need(string? value, string what) =>
        string.IsNullOrWhiteSpace(value) ? throw new CommandException($"{what} is needed.") : value;

    /// <summary>The argument's value, or a sentence saying it is missing.</summary>
    protected static T Need<T>(T? value, string what) where T : struct =>
        value ?? throw new CommandException($"{what} is needed.");
}
