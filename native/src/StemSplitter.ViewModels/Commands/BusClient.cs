using System.Text.Json;
using System.Text.Json.Serialization;
using StemSplitter.Core.Commands;

namespace StemSplitter.ViewModels.Commands;

/// <summary>What came back from a command: a value, or a sentence saying why not.</summary>
public readonly record struct CommandOutcome<T>(T? Value, string? Error)
{
    /// <summary>True when the command succeeded.</summary>
    public bool Ok => Error is null;

    /// <summary>The error's <c>code</c>, when the command named its reason (<c>models.install</c> does), else null.</summary>
    public string? ErrorCode { get; init; }

    /// <summary>The technical sentence behind <see cref="Error"/>, when the command sent one, else null.</summary>
    public string? ErrorDetail { get; init; }
}

/// <summary>
/// The view models' one way to run a command: serializes the arguments, runs them through <see cref="ICommandBus"/>,
/// and reads the result or the error. An error result is an object with an <c>error</c> member, either a string or
/// <c>{ "message": "…" }</c>; the bus produces it in one place (M11).
/// </summary>
public sealed class BusClient
{
    /// <summary>camelCase names and enums, as on the wire.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly ICommandBus _bus;

    public BusClient(ICommandBus bus) => _bus = bus;

    /// <summary>Runs a command and ignores its result value.</summary>
    public async Task<string?> RunAsync(string name, object? args = null, CancellationToken ct = default)
    {
        var outcome = await RunAsync<JsonElement>(name, args, ct).ConfigureAwait(false);
        return outcome.Error;
    }

    /// <summary>Runs a command and reads its result as <typeparamref name="T"/>.</summary>
    public Task<CommandOutcome<T>> RunAsync<T>(string name, object? args = null, CancellationToken ct = default) =>
        RunAsync<T>(name, args, progress: null, ct);

    /// <summary>Runs a command, passing on its progress reports, and reads its result as <typeparamref name="T"/>.</summary>
    public async Task<CommandOutcome<T>> RunAsync<T>(string name, object? args, IProgress<CommandProgress>? progress, CancellationToken ct = default)
    {
        JsonElement result;
        try
        {
            var element = JsonSerializer.SerializeToElement(args ?? new { }, Json);
            result = await _bus.ExecuteAsync(name, element, progress, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // A bus that throws instead of returning an error result (a lost connection, say) still gives a sentence.
            return new CommandOutcome<T>(default, ex.Message);
        }

        if (ErrorOf(result) is { } error)
            return new CommandOutcome<T>(default, error) { ErrorCode = ErrorMember(result, "code"), ErrorDetail = ErrorMember(result, "detail") };
        if (typeof(T) == typeof(JsonElement)) return new CommandOutcome<T>((T)(object)result, null);
        try
        {
            return new CommandOutcome<T>(result.Deserialize<T>(Json), null);
        }
        catch (JsonException ex)
        {
            return new CommandOutcome<T>(default, $"The app sent a reply this screen cannot read ({ex.Message}).");
        }
    }

    private static string? ErrorMember(JsonElement result, string name) =>
        result.GetProperty("error") is { ValueKind: JsonValueKind.Object } error && error.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>The error sentence in a result, or null when it is not an error.</summary>
    public static string? ErrorOf(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("error", out var error)) return null;
        return error.ValueKind switch
        {
            JsonValueKind.String => error.GetString(),
            JsonValueKind.Object when error.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String => m.GetString(),
            JsonValueKind.Null => null,
            _ => error.ToString(),
        };
    }
}
